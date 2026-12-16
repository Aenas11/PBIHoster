namespace ReportTree.Server.Services;

public class AzureAdGroupSyncHostedService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly AzureAdGroupSyncState _state;
    private readonly ILogger<AzureAdGroupSyncHostedService> _logger;

    public AzureAdGroupSyncHostedService(
        IServiceProvider serviceProvider,
        AzureAdGroupSyncState state,
        ILogger<AzureAdGroupSyncHostedService> logger)
    {
        _serviceProvider = serviceProvider;
        _state = state;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var configurationService =
                    scope.ServiceProvider.GetRequiredService<ExternalAuthConfigurationService>();
                var syncService = scope.ServiceProvider.GetRequiredService<AzureAdGroupSyncService>();
                var providers = await configurationService.GetEffectiveProvidersAsync();
                var statuses = _state.GetAll().ToDictionary(status => status.ProviderId, StringComparer.OrdinalIgnoreCase);
                var now = DateTime.UtcNow;

                foreach (var provider in providers.Where(provider =>
                             provider.Enabled && provider.GroupSyncEnabled && provider.DirectorySyncEnabled))
                {
                    var lastRun = statuses.GetValueOrDefault(provider.Id)?.LastStartedUtc;
                    if (lastRun.HasValue
                        && now - lastRun.Value < TimeSpan.FromMinutes(provider.DirectorySyncIntervalMinutes))
                    {
                        continue;
                    }

                    await syncService.SyncAsync("System", provider.Id, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Entra group synchronization cycle failed");
            }

            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
