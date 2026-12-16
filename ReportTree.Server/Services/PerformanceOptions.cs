namespace ReportTree.Server.Services;

public sealed class PerformanceOptions
{
    public int WindowMinutes { get; set; } = 60;
    public double ApiLatencyWarningMs { get; set; } = 1000;
    public double PowerBiLatencyWarningMs { get; set; } = 2000;
    public double DatabaseLatencyWarningMs { get; set; } = 250;
}
