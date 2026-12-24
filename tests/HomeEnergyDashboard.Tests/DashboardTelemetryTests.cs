using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using HomeEnergyDashboard.Infrastructure.Configuration;
using HomeEnergyDashboard.Infrastructure.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using OpenTelemetry;

namespace HomeEnergyDashboard.Tests;

public sealed class DashboardTelemetryTests
{
    [Fact]
    public async Task No_endpoint_leaves_telemetry_disabled()
    {
        await using var factory = CreateFactory(null);
        using var client = factory.CreateClient();

        Assert.Null(factory.Services.GetService<TracerProvider>());
        Assert.Null(factory.Services.GetService<MeterProvider>());
        Assert.DoesNotContain(factory.Services.GetServices<ILoggerProvider>(),
            provider => provider is OpenTelemetryLoggerProvider);
        (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Malformed_endpoint_warns_without_disclosing_its_value_or_blocking_startup()
    {
        const string sentinel = "synthetic-invalid-endpoint-sentinel";
        var logs = new CapturingLoggerProvider();
        await using var factory = CreateFactory(sentinel, builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        using var client = factory.CreateClient();

        (await client.GetAsync("/api/dashboard", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        Assert.Null(factory.Services.GetService<TracerProvider>());
        Assert.Contains("Telemetry disabled because OTEL_EXPORTER_OTLP_ENDPOINT is invalid.", logs.Messages);
        Assert.DoesNotContain(logs.Messages, message => message.Contains(sentinel, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tracing_retains_dashboard_route_but_not_probes_assets_or_request_details()
    {
        var spans = new List<Activity>();
        await using var factory = CreateFactory("http://127.0.0.1:1", builder => builder.ConfigureServices(
            services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing
                .SetSampler(new AlwaysOnSampler()).AddInMemoryExporter(spans))));
        factory.UseKestrel(0);
        using var client = factory.CreateClient();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            ActivityStopped = activity =>
            {
                if (activity.GetTagItem("http.route") as string == "/api/dashboard")
                {
                    stopped.TrySetResult();
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/dashboard?query=synthetic-secret");
        request.Headers.UserAgent.ParseAdd("synthetic-agent");
        var cancellationToken = TestContext.Current.CancellationToken;

        (await client.GetAsync("/health/live", cancellationToken)).EnsureSuccessStatusCode();
        (await client.GetAsync("/app.css", cancellationToken)).EnsureSuccessStatusCode();
        (await client.SendAsync(request, cancellationToken)).EnsureSuccessStatusCode();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.True(factory.Services.GetRequiredService<TracerProvider>().ForceFlush(2000));
        Assert.NotNull(factory.Services.GetService<MeterProvider>());
        Assert.Contains(factory.Services.GetServices<ILoggerProvider>(),
            provider => provider is OpenTelemetryLoggerProvider);
        var span = Assert.Single(spans, span => span.Kind == ActivityKind.Server);
        Assert.Equal("/api/dashboard", span.GetTagItem("http.route"));
        Assert.Equal(200, span.GetTagItem("http.response.status_code"));
        Assert.All(span.TagObjects, tag => Assert.Contains(tag.Key, new[] { "http.route", "http.response.status_code" }));
    }

    [Fact]
    public async Task Invalid_state_response_is_recorded_as_a_failed_upstream_read()
    {
        var spans = new List<Activity>();
        await using var factory = CreateFactory("http://127.0.0.1:1", builder => builder.ConfigureServices(
            services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing
                .SetSampler(new AlwaysOnSampler()).AddInMemoryExporter(spans))));
        var configuration = new EnergyRuntimeConfiguration(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Energy:Mode"] = "HomeAssistant",
                ["Energy:ProviderCoverageConfirmed"] = "true",
                ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
                ["Energy:HomeAssistant:Token"] = "synthetic-test-token"
            }).Build());
        using var client = new HttpClient(new SyntheticHandler(
            () => new(HttpStatusCode.OK) { Content = new StringContent("""{"attributes":{}}""") }));
        var entityClient = new HomeAssistantEntityClient(
            client,
            configuration,
            TimeProvider.System,
            telemetry: factory.Services.GetRequiredService<EnergyTelemetry>());

        await Assert.ThrowsAsync<EnergyDataUnavailableException>(
            () => entityClient.ReadStateAsync("sensor.synthetic_state", TestContext.Current.CancellationToken));
        Assert.True(factory.Services.GetRequiredService<TracerProvider>().ForceFlush(2000));

        var span = Assert.Single(spans, activity => activity.Kind == ActivityKind.Client);
        Assert.Equal("failure", span.GetTagItem("outcome"));
        Assert.Equal("unavailable", span.GetTagItem("error.type"));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
    }

    [Fact]
    public async Task Exported_logs_contain_only_reviewed_bodies_and_no_request_secrets()
    {
        var logs = new ConcurrentQueue<LogSnapshot>();
        await using var factory = CreateFactory("http://127.0.0.1:1", builder => builder.ConfigureServices(
            services => services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddProcessor(new CaptureExport(logs)))));
        using var client = factory.CreateClient();
        client.BaseAddress = new Uri("http://user-sentinel:password-sentinel@dashboard.example:18080/");
        var loggerFactory = factory.Services.GetRequiredService<ILoggerFactory>();
        var exception = new InvalidOperationException("exception-sentinel");
        loggerFactory.CreateLogger("Synthetic.Framework").LogWarning(exception, "Framework {Value}", "attribute-sentinel");
        loggerFactory.CreateLogger("HomeEnergyDashboard.Telemetry")
            .LogWarning(exception, "Dashboard request {DiagnosticUrl}", "raw-url-sentinel");

        var cancellationToken = TestContext.Current.CancellationToken;
        (await client.GetAsync("/unreviewed-path?query-sentinel#fragment-sentinel", cancellationToken)).Dispose();
        (await client.GetAsync("/api/dashboard?query-sentinel#fragment-sentinel", cancellationToken)).EnsureSuccessStatusCode();

        Assert.Equal(
            ["Unrecognized telemetry diagnostic.", "Dashboard request http://dashboard.example:18080/api/dashboard"],
            logs.Select(log => log.Body).Where(body => body?.StartsWith("Energy poll ", StringComparison.Ordinal) != true));
        Assert.All(logs, log =>
        {
            Assert.Empty(log.Attributes);
            Assert.Null(log.FormattedMessage);
            Assert.Null(log.Exception);
        });
    }

    [Fact]
    public async Task Otlp_http_delivers_all_signals_and_keeps_sensitive_values_out_of_the_wire_payloads()
    {
        const string host = "ha-sentinel.example";
        const string entity = "sensor.entity_sentinel";
        const string token = "token-sentinel";
        const string reading = "reading-sentinel";
        const string query = "upstream-query-sentinel";
        const string fragment = "upstream-fragment-sentinel";
        const string userInfo = "userinfo-sentinel";
        const string payload = "provider-payload-sentinel";
        const string resource = "resource-sentinel";
        const string requestQuery = "wire-query-sentinel";
        const string dashboardHost = "dashboard-sentinel.example";
        const string dashboardBody = $"Dashboard request http://{dashboardHost}/api/dashboard";
        const string serviceName = "synthetic-otel-test";
        var ct = TestContext.Current.CancellationToken;
        var exports = new ConcurrentDictionary<string, ConcurrentQueue<string>>();
        var requestLogReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestTraceReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logs = new ConcurrentQueue<LogSnapshot>();
        var spans = new List<Activity>();
        await using var receiver = BuildReceiver();
        receiver.MapPost("/v1/{signal}", async (string signal, HttpRequest request) =>
        {
            using var body = new MemoryStream();
            await request.Body.CopyToAsync(body, ct);
            var wire = Encoding.Latin1.GetString(body.ToArray());
            exports.GetOrAdd(signal, _ => new()).Enqueue(wire);
            if (signal == "logs" && wire.Contains(dashboardBody, StringComparison.Ordinal))
            {
                requestLogReceived.TrySetResult();
            }
            if (signal == "traces" && wire.Contains("/api/dashboard", StringComparison.Ordinal))
            {
                requestTraceReceived.TrySetResult();
            }
            return Results.Ok();
        });
        await receiver.StartAsync(ct);

        var config = new EnergyRuntimeConfiguration(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Energy:Mode"] = "HomeAssistant",
                ["Energy:ProviderCoverageConfirmed"] = "true",
                ["Energy:HomeAssistant:BaseUrl"] = $"https://{host}/?{query}#{fragment}",
                ["Energy:HomeAssistant:Token"] = token
            }).Build());
        using var client = new HttpClient(new SyntheticHandler(
            () => new(HttpStatusCode.OK) { Content = new StringContent($$"""{"state":"{{reading}}"}""") },
            () => throw new HttpRequestException(token),
            () => throw new TaskCanceledException(query),
            () => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { service_response = new { data = payload } }) }));
        var socket = new FakeHomeAssistantWebSocket(token, _ => [new
        {
            id = 1, type = "result", success = true, result = new Dictionary<string, object> { [entity] = Array.Empty<object>() }
        }]);
        await using (var factory = CreateFactory(receiver.Urls.Single(), builder =>
        {
            builder.UseSetting("OTEL_SERVICE_NAME", serviceName);
            builder.UseSetting("OTEL_RESOURCE_ATTRIBUTES", $"synthetic.untrusted={resource}");
            builder.ConfigureServices(services =>
            {
                services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddProcessor(new CaptureExport(logs)));
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));
            });
        }))
        {
            factory.UseKestrel(0);
            using var dashboard = factory.CreateClient();
            var telemetry = factory.Services.GetRequiredService<EnergyTelemetry>();
            var ha = new HomeAssistantEntityClient(client, config, TimeProvider.System, socket, telemetry);
            var now = DateTimeOffset.UtcNow;

            Assert.Equal(reading, (await ha.ReadStateAsync(entity, ct)).State);
            await Assert.ThrowsAsync<HttpRequestException>(() => ha.ReadStateAsync(entity, ct));
            await Assert.ThrowsAsync<TaskCanceledException>(() => ha.ReadStateAsync(entity, ct));
            await ha.ReadEnergyStatisticsAsync(entity, now.AddHours(-1), now, ct);
            Assert.Equal(payload, (await ha.ReadSolarForecastAsync(payload, ct)).GetProperty("data").GetString());
            var failing = new HomeAssistantEntityClient(client, config, TimeProvider.System,
                new FailingSocket(new WebSocketException(token)), telemetry);
            await Assert.ThrowsAsync<EnergyDataUnavailableException>(() => failing.ReadHourlyWeatherAsync(entity, ct));
            var timingOut = new HomeAssistantEntityClient(client, config, TimeProvider.System,
                new FailingSocket(new TaskCanceledException(query)), telemetry);
            await Assert.ThrowsAsync<TaskCanceledException>(() => timingOut.ReadHourlyWeatherAsync(entity, ct));

            var requestUri = new UriBuilder(dashboard.BaseAddress!)
            {
                Path = "/api/dashboard", UserName = userInfo, Query = requestQuery
            }.Uri;
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Host = dashboardHost;
            using var response = await dashboard.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            Assert.True(factory.Services.GetRequiredService<MeterProvider>().ForceFlush(5000));
            await Task.WhenAll(requestLogReceived.Task, requestTraceReceived.Task)
                .WaitAsync(TimeSpan.FromSeconds(15), ct);
        }

        var bodies = logs.Select(log => log.Body!).Where(body => body.StartsWith("Home Assistant ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, bodies.Count(body => body == $"Home Assistant request https://{host}/api/states/{entity}"));
        Assert.Equal(3, bodies.Count(body => body == $"Home Assistant request wss://{host}/api/websocket"));
        Assert.Contains($"Home Assistant request https://{host}/api/services/forecast_solar/get_forecast", bodies);
        Assert.Equal(7, bodies.Length);
        Assert.Single(logs, log => log.Body == dashboardBody);
        Assert.All(logs, log =>
        {
            Assert.Empty(log.Attributes);
            Assert.Null(log.Exception);
            Assert.Null(log.FormattedMessage);
        });
        var upstream = spans.Where(span => span.Kind == ActivityKind.Client).ToArray();
        Assert.Equal(new[] { "success", "failure", "timeout", "success", "success", "failure", "timeout" },
            upstream.Select(span => span.GetTagItem("outcome") as string));
        Assert.All(upstream, span =>
        {
            Assert.Equal("home-assistant", span.GetTagItem("peer.service"));
            Assert.Empty(span.Events);
            Assert.All(span.TagObjects, tag => Assert.Contains(tag.Key, new[] { "energy.area", "outcome", "peer.service", "error.type" }));
        });

        Assert.Equal(new[] { "logs", "metrics", "traces" }, exports.Keys.Order());
        foreach (var (signal, batches) in exports)
        {
            var wire = string.Concat(batches);
            Assert.Contains(serviceName, wire);
            Assert.All(new[] { token, reading, query, fragment, userInfo, payload, resource, requestQuery, "return_response" },
                sentinel => Assert.DoesNotContain(sentinel, wire));

            var allowedBodies = signal == "logs" ? bodies.Append(dashboardBody).ToArray() : [];
            foreach (var bodyGroup in allowedBodies.GroupBy(body => body))
            {
                Assert.Equal(bodyGroup.Count(), Regex.Count(wire, Regex.Escape(bodyGroup.Key)));
            }
            foreach (var sentinel in new[] { host, entity, dashboardHost })
            {
                Assert.Equal(allowedBodies.Count(body => body.Contains(sentinel, StringComparison.Ordinal)),
                    Regex.Count(wire, Regex.Escape(sentinel)));
            }
        }
        Assert.Contains("home-assistant states", string.Concat(exports["traces"]));
        Assert.Contains("/api/dashboard", string.Concat(exports["traces"]));
        Assert.Contains("home_energy.poll.count", string.Concat(exports["metrics"]));
    }

    [Fact]
    public async Task A_stalled_otlp_receiver_does_not_block_health_requests_or_polling()
    {
        var ct = TestContext.Current.CancellationToken;
        var exporting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var receiver = BuildReceiver();
        receiver.MapPost("/v1/logs", async (HttpContext context) =>
        {
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            exporting.TrySetResult();
            await resume.Task.WaitAsync(context.RequestAborted);
            return Results.StatusCode(503);
        });
        await receiver.StartAsync(ct);

        await using var factory = CreateFactory(receiver.Urls.Single(), builder =>
            builder.UseSetting("Energy:Polling:GridSeconds", "1"));
        using var client = factory.CreateClient();
        try
        {
            await exporting.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            using var liveness = await client.GetAsync("/health/live", deadline.Token);
            liveness.EnsureSuccessStatusCode();
            var sources = await client.GetFromJsonAsync<Dictionary<string, string>>("/health/sources", deadline.Token);
            Assert.NotNull(sources);
            Assert.Equal(5, sources.Count);
            Assert.All(sources.Values, status => Assert.Equal("Available", status));

            var cache = factory.Services.GetRequiredService<DashboardCache>();
            var lastPoll = cache.GetSnapshot().Grid.RetrievedAtUtc;
            Assert.NotNull(lastPoll);
            while (cache.GetSnapshot().Grid.RetrievedAtUtc is not { } current || current <= lastPoll)
            {
                await Task.Delay(50, deadline.Token);
            }
            using var dashboard = await client.GetAsync("/api/dashboard", deadline.Token);
            dashboard.EnsureSuccessStatusCode();
        }
        finally
        {
            resume.TrySetResult();
        }
    }

    private static WebApplication BuildReceiver()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        return builder.Build();
    }

    private static WebApplicationFactory<Program> CreateFactory(string? endpoint, Action<IWebHostBuilder>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Energy:Mode", "Synthetic");
            builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", endpoint ?? "");
            builder.UseSetting("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf");
            configure?.Invoke(builder);
        });

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
        }

    }

    private sealed record LogSnapshot(string? Body, string? FormattedMessage, Exception? Exception,
        KeyValuePair<string, object?>[] Attributes);

    private sealed class CaptureExport(ConcurrentQueue<LogSnapshot> logs) : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord record) =>
            logs.Enqueue(new(record.Body, record.FormattedMessage, record.Exception, record.Attributes?.ToArray() ?? []));
    }

    private sealed class SyntheticHandler(params Func<HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        private int _next;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responses[_next++]());
    }

    private sealed class FailingSocket(Exception error) : IHomeAssistantWebSocketConnector
    {
        public Task<WebSocket> ConnectAsync(Uri uri, CancellationToken cancellationToken) => Task.FromException<WebSocket>(error);
    }
}
