using System.Diagnostics;
using ReportTree.Server.Services;

namespace ReportTree.Server.Middleware;

public sealed class PerformanceMetricsMiddleware
{
    private readonly RequestDelegate _next;

    public PerformanceMetricsMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, MetricsService metrics)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            var excluded = context.Request.Path.StartsWithSegments("/metrics")
                || context.Request.Path.StartsWithSegments("/health")
                || context.Request.Path.StartsWithSegments("/ready");
            if (!excluded)
            {
                var route = context.GetEndpoint()?.DisplayName
                    ?? context.Request.Method + " " + context.Request.Path;
                metrics.RecordRequest(route, context.Response.StatusCode, stopwatch.Elapsed.TotalMilliseconds);
            }
        }
    }
}
