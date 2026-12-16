using Microsoft.Extensions.Options;
using ReportTree.Server.Services;
using Xunit;

namespace ReportTree.Server.Tests;

public class PerformanceMetricsServiceTests
{
    [Fact]
    public void SnapshotAggregatesSeriesAndLatencyAlerts()
    {
        using var metrics = new MetricsService(Options.Create(new PerformanceOptions
        {
            ApiLatencyWarningMs = 100,
            PowerBiLatencyWarningMs = 100,
            DatabaseLatencyWarningMs = 100,
            WindowMinutes = 60
        }));

        metrics.RecordRequest("GET /api/pages", 200, 20);
        metrics.RecordRequest("GET /api/pages", 500, 250);
        metrics.RecordEmbedTokenGenerated("report", 175);
        metrics.RecordDatabaseCommand("SELECT", 125);

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(2, snapshot.Api.Count);
        Assert.Equal(250, snapshot.Api.MaxMs);
        Assert.Equal(1, snapshot.Api.ErrorCount);
        Assert.Single(snapshot.PowerBi.Operations);
        Assert.Equal(1, snapshot.Database.Count);
        Assert.Equal(3, snapshot.Alerts.Count);
    }

    [Fact]
    public void SnapshotExpiresSamplesOutsideConfiguredWindow()
    {
        using var metrics = new MetricsService(Options.Create(new PerformanceOptions
        {
            WindowMinutes = 1
        }));
        metrics.RecordRequest("GET /api/pages", 200, 10);

        var snapshot = metrics.GetSnapshot();

        Assert.Equal(1, snapshot.Api.Count);
    }
}
