using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using HomeEnergyDashboard.Infrastructure.Data;
using Microsoft.AspNetCore.Routing;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace HomeEnergyDashboard.Web;

internal static class DashboardTelemetry
{
    private const string EndpointKey = "OTEL_EXPORTER_OTLP_ENDPOINT";
    private const string ProtocolKey = "OTEL_EXPORTER_OTLP_PROTOCOL";
    private const string ServiceNameKey = "OTEL_SERVICE_NAME";
    private const string LogCategory = "HomeEnergyDashboard.Telemetry";
    private const string DashboardRequest = "Dashboard request {DiagnosticUrl}";
    private const string UpstreamRequest = "Home Assistant request {DiagnosticUrl}";
    private const string PollCompleted = "Energy poll {DiagnosticPoll}";

    public static string? AddDashboardTelemetry(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        var endpoint = configuration[EndpointKey];
        if (string.IsNullOrEmpty(endpoint))
        {
            return null;
        }

        if (!TryGetOtlpEndpoint(endpoint, out var endpointUri))
        {
            return EndpointKey;
        }

        foreach (var signal in new[] { "LOGS", "METRICS", "TRACES" })
        {
            var key = $"OTEL_EXPORTER_OTLP_{signal}_ENDPOINT";
            if (configuration[key] is { Length: > 0 } signalEndpoint && !TryGetOtlpEndpoint(signalEndpoint, out _))
            {
                return key;
            }
        }

        var protocol = configuration[ProtocolKey];
        if (!string.IsNullOrEmpty(protocol) && protocol is not ("grpc" or "http/protobuf"))
        {
            return ProtocolKey;
        }

        var serviceName = configuration[ServiceNameKey];
        if (!string.IsNullOrEmpty(serviceName)
            && (serviceName.Length > 64 || serviceName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))))
        {
            return ServiceNameKey;
        }

        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(
            (category, _) => category == LogCategory);

        builder.Services.AddSingleton(services =>
        {
            var logger = CreateTelemetryLogger(services);
            return new EnergyTelemetry(services.GetRequiredService<IMeterFactory>(), services.GetRequiredService<DashboardCache>(),
                services.GetRequiredService<TimeProvider>(),
                url => logger.LogInformation(UpstreamRequest, new ReviewedUrl(url)),
                (area, outcome) => logger.Log(outcome == "success" ? LogLevel.Information : LogLevel.Warning,
                    PollCompleted, new ReviewedPoll(area, outcome)));
        });

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.Clear()
                .AddService(string.IsNullOrEmpty(serviceName) ? "home-energy-dashboard" : serviceName,
                    autoGenerateServiceInstanceId: false)
                .AddTelemetrySdk())
            .WithLogging(logging => logging.AddProcessor(new SafeLogProcessor()), options =>
            {
                options.IncludeScopes = false;
                options.IncludeFormattedMessage = false;
            })
            .WithTracing(tracing => tracing.AddSource(EnergyTelemetry.Name)
                .AddAspNetCoreInstrumentation(options =>
                {
                    options.Filter = context => IsDashboardRoute(context.Request.Path.Value);
                    options.RecordException = false;
                    options.EnableAspNetCoreSignalRSupport = false;
                    options.EnableRazorComponentsSupport = false;
                })
                .AddProcessor(new SafeSpanProcessor()))
            .WithMetrics(metrics => metrics
                .AddMeter(EnergyTelemetry.Name)
                .AddRuntimeInstrumentation()
                .AddView(instrument => instrument.Meter.Name != "Microsoft.AspNetCore.Hosting"
                    ? null
                    : instrument.Name == "http.server.request.duration"
                        ? new MetricStreamConfiguration { TagKeys = ["http.route", "http.response.status_code"] }
                        : MetricStreamConfiguration.Drop)
                .AddMeter("Microsoft.AspNetCore.Hosting"))
            .UseOtlpExporter(protocol == "grpc" ? OtlpExportProtocol.Grpc : OtlpExportProtocol.HttpProtobuf, endpointUri);

        return null;
    }

    public static async Task LogRequestAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint() is RouteEndpoint endpoint
            && endpoint.RoutePattern is { RawText: { } route }
            && IsDashboardRoute(context.Request.Path.Value)
            && IsDashboardRoute(route = "/" + route.TrimStart('/'))
            && TryGetOrigin(context.Request, out var origin))
        {
            CreateTelemetryLogger(context.RequestServices).LogInformation(DashboardRequest, new ReviewedUrl(origin + route));
        }

        await next(context);
    }

    private static bool IsDashboardRoute(string? path) => path is "/" or "/api/dashboard";

    private static ILogger CreateTelemetryLogger(IServiceProvider services) => services.GetServices<ILoggerProvider>()
        .OfType<OpenTelemetryLoggerProvider>().Single().CreateLogger(LogCategory);

    private readonly record struct ReviewedUrl(string Value);
    private readonly record struct ReviewedPoll(string Area, string Outcome);

    private static bool TryGetOtlpEndpoint(string value,
        [NotNullWhen(true)] out Uri? uri) =>
        Uri.TryCreate(value, UriKind.Absolute, out uri)
        && uri.Scheme is "http" or "https" && uri.Host.Length > 0
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.Query.Length == 0;

    private static bool TryGetOrigin(HttpRequest request, out string origin)
    {
        origin = "";
        if (request.Scheme is not ("http" or "https")
            || !Uri.TryCreate($"{request.Scheme}://{request.Host.ToUriComponent()}", UriKind.Absolute, out var uri)
            || uri.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic
            || uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return false;
        }

        origin = uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
        return true;
    }

    private sealed class SafeSpanProcessor : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity activity)
        {
            if (activity.Kind == ActivityKind.Server)
            {
                activity.DisplayName = activity.GetTagItem("http.route") switch
                {
                    "/" => "/",
                    "/api/dashboard" => "/api/dashboard",
                    _ => "Dashboard request"
                };
                if (activity.GetTagItem("http.route") is not ("/" or "/api/dashboard"))
                {
                    activity.SetTag("http.route", null);
                }
            }

            foreach (var tag in activity.TagObjects.ToArray())
            {
                if (tag.Key is not ("http.route" or "http.response.status_code"
                    or "energy.area" or "outcome" or "peer.service" or "error.type"))
                {
                    activity.SetTag(tag.Key, null);
                }
            }

            activity.TraceStateString = null;
            activity.SetStatus(activity.Status);
        }
    }

    private sealed class SafeLogProcessor : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord record)
        {
            var attributes = record.Attributes;
            var url = attributes?.FirstOrDefault(attribute => attribute.Key == "DiagnosticUrl").Value;
            record.Body = (record.Body, url) switch
            {
                (DashboardRequest, ReviewedUrl reviewed) => $"Dashboard request {reviewed.Value}",
                (UpstreamRequest, ReviewedUrl reviewed) => $"Home Assistant request {reviewed.Value}",
                (PollCompleted, _) when attributes?.FirstOrDefault(attribute => attribute.Key == "DiagnosticPoll").Value
                    is ReviewedPoll poll => $"Energy poll {poll.Area}: {poll.Outcome}",
                _ => "Unrecognized telemetry diagnostic."
            };
            record.CategoryName = LogCategory;
            record.EventId = default;
            record.FormattedMessage = null;
            record.Exception = null;
            record.Attributes = [];
        }
    }
}
