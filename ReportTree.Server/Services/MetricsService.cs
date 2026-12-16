using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;

namespace ReportTree.Server.Services;

public sealed class MetricsService : IDisposable
{
    public const string MeterName = "ReportTree.BusinessMetrics";

    private readonly Meter _meter;
    private readonly Counter<long> _analyticsEventsAccepted;
    private readonly Counter<long> _analyticsEventsRejected;
    private readonly Histogram<double> _analyticsIngestDurationMs;
    private readonly Counter<long> _embedTokensGenerated;
    private readonly Histogram<double> _embedTokenGenerationDurationMs;
    private readonly Counter<long> _apiRequests;
    private readonly Histogram<double> _apiDurationMs;
    private readonly Histogram<double> _databaseDurationMs;
    private readonly ConcurrentQueue<PerformanceSample> _samples = new();
    private readonly ConcurrentQueue<PerformanceAlert> _alerts = new();
    private readonly PerformanceOptions _options;

    public MetricsService(IOptions<PerformanceOptions> options)
    {
        _options = options.Value;
        _meter = new Meter(MeterName, "1.0.0");
        _analyticsEventsAccepted = _meter.CreateCounter<long>("analytics.events.accepted");
        _analyticsEventsRejected = _meter.CreateCounter<long>("analytics.events.rejected");
        _analyticsIngestDurationMs = _meter.CreateHistogram<double>("analytics.ingest.duration.ms", unit: "ms");
        _embedTokensGenerated = _meter.CreateCounter<long>("powerbi.embed_tokens.generated");
        _embedTokenGenerationDurationMs = _meter.CreateHistogram<double>("powerbi.embed_tokens.generation.duration.ms", unit: "ms");
        _apiRequests = _meter.CreateCounter<long>("http.requests.count");
        _apiDurationMs = _meter.CreateHistogram<double>("http.request.duration.ms", unit: "ms");
        _databaseDurationMs = _meter.CreateHistogram<double>("database.command.duration.ms", unit: "ms");
    }

    public void RecordAnalyticsIngest(int accepted, int rejected, double durationMs)
    {
        if (accepted > 0)
        {
            _analyticsEventsAccepted.Add(accepted);
        }

        if (rejected > 0)
        {
            _analyticsEventsRejected.Add(rejected);
        }

        _analyticsIngestDurationMs.Record(Math.Max(0, durationMs));
    }

    public void RecordEmbedTokenGenerated(string embedType, double durationMs)
    {
        var tag = KeyValuePair.Create<string, object?>("embed_type", embedType);
        _embedTokensGenerated.Add(1, tag);
        _embedTokenGenerationDurationMs.Record(Math.Max(0, durationMs), tag);
        AddSample("powerbi", embedType, durationMs, 200);
    }

    public void RecordRequest(string route, int statusCode, double durationMs)
    {
        var tags = new[]
        {
            KeyValuePair.Create<string, object?>("route", route),
            KeyValuePair.Create<string, object?>("status_code", statusCode)
        };
        _apiRequests.Add(1, tags);
        _apiDurationMs.Record(Math.Max(0, durationMs), tags);
        AddSample("api", route, durationMs, statusCode);
    }

    public void RecordDatabaseCommand(string operation, double durationMs)
    {
        var tag = KeyValuePair.Create<string, object?>("operation", operation);
        _databaseDurationMs.Record(Math.Max(0, durationMs), tag);
        AddSample("database", operation, durationMs, 200);
    }

    public PerformanceSnapshot GetSnapshot()
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-Math.Max(1, _options.WindowMinutes));
        Prune(cutoff);
        var samples = _samples.Where(sample => sample.Timestamp >= cutoff).ToList();
        var alerts = _alerts.Where(alert => alert.Timestamp >= cutoff).OrderByDescending(alert => alert.Timestamp).ToList();
        return new PerformanceSnapshot(
            DateTimeOffset.UtcNow,
            BuildSeries(samples, "api"),
            BuildSeries(samples, "powerbi"),
            BuildSeries(samples, "database"),
            alerts);
    }

    private void AddSample(string category, string name, double durationMs, int statusCode)
    {
        var timestamp = DateTimeOffset.UtcNow;
        _samples.Enqueue(new PerformanceSample(timestamp, category, name, Math.Max(0, durationMs), statusCode));
        while (_samples.Count > 50_000)
        {
            _samples.TryDequeue(out _);
        }

        var threshold = category switch
        {
            "api" => _options.ApiLatencyWarningMs,
            "powerbi" => _options.PowerBiLatencyWarningMs,
            "database" => _options.DatabaseLatencyWarningMs,
            _ => double.MaxValue
        };
        if (durationMs <= threshold && statusCode < 500)
        {
            return;
        }

        _alerts.Enqueue(new PerformanceAlert(
            timestamp,
            category,
            name,
            durationMs,
            statusCode,
            statusCode >= 500 ? "Request failure" : $"Latency exceeded {threshold:N0} ms"));
        while (_alerts.Count > 2_000)
        {
            _alerts.TryDequeue(out _);
        }
    }

    private void Prune(DateTimeOffset cutoff)
    {
        while (_samples.TryPeek(out var sample) && sample.Timestamp < cutoff)
        {
            _samples.TryDequeue(out _);
        }

        while (_alerts.TryPeek(out var alert) && alert.Timestamp < cutoff)
        {
            _alerts.TryDequeue(out _);
        }
    }

    private static PerformanceSeries BuildSeries(
        IReadOnlyList<PerformanceSample> samples,
        string category)
    {
        var categorySamples = samples.Where(sample => sample.Category == category).ToList();
        var durations = categorySamples.Select(sample => sample.DurationMs).OrderBy(value => value).ToList();
        return new PerformanceSeries(
            categorySamples.Count,
            durations.Count == 0 ? 0 : durations.Average(),
            Percentile(durations, 0.95),
            durations.Count == 0 ? 0 : durations[^1],
            categorySamples.Count(sample => sample.StatusCode >= 500),
            categorySamples
                .GroupBy(sample => sample.Name)
                .Select(group => new PerformanceOperation(
                    group.Key,
                    group.Count(),
                    group.Average(sample => sample.DurationMs),
                    group.Max(sample => sample.DurationMs)))
                .OrderByDescending(operation => operation.AverageMs)
                .Take(10)
                .ToList());
    }

    private static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var index = (int)Math.Ceiling(percentile * values.Count) - 1;
        return values[Math.Clamp(index, 0, values.Count - 1)];
    }

    public void Dispose()
    {
        _meter.Dispose();
    }
}

public sealed record PerformanceSample(
    DateTimeOffset Timestamp,
    string Category,
    string Name,
    double DurationMs,
    int StatusCode);

public sealed record PerformanceAlert(
    DateTimeOffset Timestamp,
    string Category,
    string Operation,
    double DurationMs,
    int StatusCode,
    string Message);

public sealed record PerformanceOperation(
    string Operation,
    int Count,
    double AverageMs,
    double MaxMs);

public sealed record PerformanceSeries(
    int Count,
    double AverageMs,
    double P95Ms,
    double MaxMs,
    int ErrorCount,
    IReadOnlyList<PerformanceOperation> Operations);

public sealed record PerformanceSnapshot(
    DateTimeOffset CapturedAt,
    PerformanceSeries Api,
    PerformanceSeries PowerBi,
    PerformanceSeries Database,
    IReadOnlyList<PerformanceAlert> Alerts);
