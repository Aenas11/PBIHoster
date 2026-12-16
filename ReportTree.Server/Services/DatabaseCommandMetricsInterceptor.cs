using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ReportTree.Server.Services;

public sealed class DatabaseCommandMetricsInterceptor : DbCommandInterceptor
{
    private readonly MetricsService _metrics;

    public DatabaseCommandMetricsInterceptor(MetricsService metrics)
    {
        _metrics = metrics;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        _metrics.RecordDatabaseCommand(
            CommandName(command.CommandText),
            eventData.Duration.TotalMilliseconds);
        return await ValueTask.FromResult(result);
    }

    public override DbDataReader ReaderExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result)
    {
        _metrics.RecordDatabaseCommand(CommandName(command.CommandText), eventData.Duration.TotalMilliseconds);
        return result;
    }

    public override async ValueTask<int> NonQueryExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        _metrics.RecordDatabaseCommand(CommandName(command.CommandText), eventData.Duration.TotalMilliseconds);
        return await ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result)
    {
        _metrics.RecordDatabaseCommand(CommandName(command.CommandText), eventData.Duration.TotalMilliseconds);
        return result;
    }

    public override async ValueTask<object?> ScalarExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result,
        CancellationToken cancellationToken = default)
    {
        _metrics.RecordDatabaseCommand(CommandName(command.CommandText), eventData.Duration.TotalMilliseconds);
        return await ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result)
    {
        _metrics.RecordDatabaseCommand(CommandName(command.CommandText), eventData.Duration.TotalMilliseconds);
        return result;
    }

    private static string CommandName(string commandText)
    {
        var trimmed = commandText.AsSpan().TrimStart();
        var end = trimmed.IndexOfAny([' ', '\r', '\n', '\t']);
        return end < 0 ? trimmed.ToString() : trimmed[..end].ToString();
    }
}
