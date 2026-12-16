using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReportTree.Server.Services;

namespace ReportTree.Server.Controllers;

[ApiController]
[Route("api/admin/performance")]
[Authorize(Roles = "Admin")]
public sealed class PerformanceController : ControllerBase
{
    private readonly MetricsService _metrics;

    public PerformanceController(MetricsService metrics)
    {
        _metrics = metrics;
    }

    [HttpGet]
    public ActionResult<PerformanceSnapshot> Get()
    {
        return Ok(_metrics.GetSnapshot());
    }

    [HttpGet("process")]
    public ActionResult<ProcessPerformanceResponse> GetProcess()
    {
        using var process = Process.GetCurrentProcess();
        var workingSet = process.WorkingSet64;
        var managedMemory = GC.GetTotalMemory(false);
        var uptime = DateTime.UtcNow - process.StartTime.ToUniversalTime();
        var drive = new DriveInfo(Path.GetPathRoot(Environment.CurrentDirectory) ?? "/");
        return Ok(new ProcessPerformanceResponse(
            process.TotalProcessorTime.TotalMilliseconds,
            workingSet,
            managedMemory,
            drive.TotalSize - drive.AvailableFreeSpace,
            drive.TotalSize,
            uptime));
    }
}

public sealed record ProcessPerformanceResponse(
    double ProcessorTimeMs,
    long WorkingSetBytes,
    long ManagedMemoryBytes,
    long DiskUsedBytes,
    long DiskTotalBytes,
    TimeSpan Uptime);
