using System.Diagnostics;
using System.Diagnostics.Metrics;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed class EnergyTelemetry
{
    public const string Name = "HomeEnergyDashboard";
    private static readonly ActivitySource Activities = new(Name);
    private readonly TimeProvider _timeProvider;
    private readonly Action<string> _logUpstreamUrl;
    private readonly Action<string, string>? _logPoll;
    private readonly Histogram<double> _pollDuration;
    private readonly Counter<long> _pollCount;

    public EnergyTelemetry(IMeterFactory meters, DashboardCache cache, TimeProvider timeProvider,
        Action<string> logUpstreamUrl, Action<string, string>? logPoll = null)
    {
        _timeProvider = timeProvider;
        _logUpstreamUrl = logUpstreamUrl;
        _logPoll = logPoll;
        var meter = meters.Create(Name);
        _pollDuration = meter.CreateHistogram<double>("home_energy.poll.duration", "s");
        _pollCount = meter.CreateCounter<long>("home_energy.poll.count");
        meter.CreateObservableGauge("home_energy.data.age", () =>
            from area in Enum.GetValues<EnergyArea>()
            let timestamp = cache.GetLastSuccess(area)
            where timestamp.HasValue
            select new Measurement<double>(Math.Max(0, (timeProvider.GetUtcNow() - timestamp.GetValueOrDefault()).TotalSeconds),
                new KeyValuePair<string, object?>("energy.area", AreaName(area))), "s");
    }

    internal static Activity? StartPoll(EnergyArea area)
    {
        var span = Activities.StartActivity($"poll {AreaName(area)}");
        span?.SetTag("energy.area", AreaName(area));
        return span;
    }

    internal void RecordPoll(Activity? span, EnergyArea area, PollOutcome outcome, long startedAt)
    {
        var outcomeName = OutcomeName(outcome);
        span?.SetTag("outcome", outcomeName);
        if (outcome != PollOutcome.Success)
        {
            span?.SetStatus(ActivityStatusCode.Error);
        }

        var tags = new TagList { { "energy.area", AreaName(area) }, { "outcome", outcomeName } };
        _pollDuration.Record(_timeProvider.GetElapsedTime(startedAt).TotalSeconds, tags);
        _pollCount.Add(1, tags);
        _logPoll?.Invoke(AreaName(area), outcomeName);
    }

    internal async Task<T> ReadUpstreamAsync<T>(HomeAssistantOperation operation, Uri uri, string? entityId,
        Func<Task<T>> read, CancellationToken cancellationToken)
    {
        var area = Activity.Current?.GetTagItem("energy.area");
        using var span = Activities.StartActivity($"home-assistant {operation switch
        {
            HomeAssistantOperation.States => "states",
            HomeAssistantOperation.History => "history",
            HomeAssistantOperation.ForecastAction => "forecast-action",
            HomeAssistantOperation.ForecastSubscribe => "forecast-subscribe",
            HomeAssistantOperation.Statistics => "statistics",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        }}", ActivityKind.Client);
        span?.SetTag("energy.area", area);
        span?.SetTag("peer.service", "home-assistant");
        var path = operation switch
        {
            HomeAssistantOperation.States when IsEntityId(entityId) => $"/api/states/{entityId}",
            HomeAssistantOperation.History => "/api/history/period",
            HomeAssistantOperation.ForecastAction => "/api/services/forecast_solar/get_forecast",
            HomeAssistantOperation.ForecastSubscribe or HomeAssistantOperation.Statistics => "/api/websocket",
            _ => null
        };
        if (path is not null)
        {
            _logUpstreamUrl(uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + path);
        }

        try
        {
            var result = await read();
            span?.SetTag("outcome", OutcomeName(PollOutcome.Success));
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            SetError(span, PollOutcome.Timeout, UpstreamError.Timeout);
            throw;
        }
        catch (EnergyDataUnavailableException)
        {
            SetError(span, PollOutcome.Failure, UpstreamError.Unavailable);
            throw;
        }
        catch (HttpRequestException)
        {
            SetError(span, PollOutcome.Failure, UpstreamError.RequestFailed);
            throw;
        }
    }

    private static void SetError(Activity? span, PollOutcome outcome, UpstreamError error)
    {
        span?.SetStatus(ActivityStatusCode.Error);
        span?.SetTag("outcome", OutcomeName(outcome));
        span?.SetTag("error.type", error switch
        {
            UpstreamError.Timeout => "timeout",
            UpstreamError.Unavailable => "unavailable",
            UpstreamError.RequestFailed => "request-failed",
            _ => throw new ArgumentOutOfRangeException(nameof(error))
        });
    }

    private static bool IsEntityId(string? entityId) =>
        entityId is { Length: > 2 and <= 255 } && !entityId.EndsWith('\n')
        && EnergyRuntimeConfiguration.EntityIdPattern().IsMatch(entityId);

    private static string AreaName(EnergyArea area) => area switch
    {
        EnergyArea.Prices => "prices",
        EnergyArea.Solar => "solar",
        EnergyArea.Grid => "grid",
        EnergyArea.Vehicle => "vehicle",
        EnergyArea.Weather => "weather",
        _ => throw new ArgumentOutOfRangeException(nameof(area))
    };

    private static string OutcomeName(PollOutcome outcome) => outcome switch
    {
        PollOutcome.Success => "success",
        PollOutcome.Failure => "failure",
        PollOutcome.Timeout => "timeout",
        PollOutcome.InvalidConfiguration => "invalid-configuration",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };

    private enum UpstreamError { Timeout, Unavailable, RequestFailed }
}

internal enum PollOutcome { Success, Failure, Timeout, InvalidConfiguration }

internal enum HomeAssistantOperation { States, History, ForecastAction, ForecastSubscribe, Statistics }
