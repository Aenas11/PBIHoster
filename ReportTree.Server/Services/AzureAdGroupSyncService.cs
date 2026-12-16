using ReportTree.Server.Models;
using ReportTree.Server.Persistance;
using ReportTree.Server.Security;

namespace ReportTree.Server.Services;

public sealed record AzureAdGroupSyncResult(
    string ProviderId,
    bool Success,
    int GroupsUpdated,
    int UsersAffected,
    string? Error);

public sealed record AzureAdGroupSyncStatus(
    string ProviderId,
    bool Running,
    DateTime? LastStartedUtc,
    DateTime? LastCompletedUtc,
    DateTime? LastSucceededUtc,
    string? LastError,
    int GroupsUpdated,
    int UsersAffected);

public class AzureAdGroupSyncState
{
    private readonly object _lock = new();
    private readonly Dictionary<string, AzureAdGroupSyncStatus> _statuses =
        new(StringComparer.OrdinalIgnoreCase);

    public bool TryStart(string providerId, DateTime now)
    {
        lock (_lock)
        {
            if (_statuses.TryGetValue(providerId, out var current) && current.Running)
            {
                return false;
            }

            _statuses[providerId] = new AzureAdGroupSyncStatus(
                providerId,
                true,
                now,
                current?.LastCompletedUtc,
                current?.LastSucceededUtc,
                current?.LastError,
                current?.GroupsUpdated ?? 0,
                current?.UsersAffected ?? 0);
            return true;
        }
    }

    public void Complete(string providerId, AzureAdGroupSyncResult result, DateTime now)
    {
        lock (_lock)
        {
            var current = _statuses[providerId];
            _statuses[providerId] = new AzureAdGroupSyncStatus(
                providerId,
                false,
                current.LastStartedUtc,
                now,
                result.Success ? now : current.LastSucceededUtc,
                result.Error,
                result.GroupsUpdated,
                result.UsersAffected);
        }
    }

    public IReadOnlyList<AzureAdGroupSyncStatus> GetAll()
    {
        lock (_lock)
        {
            return _statuses.Values
                .OrderBy(status => status.ProviderId, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}

public class AzureAdGroupSyncService
{
    private readonly ExternalAuthConfigurationService _configurationService;
    private readonly IAzureAdDirectoryClient _directoryClient;
    private readonly IUserRepository _userRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly AuditLogService _auditLogService;
    private readonly AzureAdGroupSyncState _state;
    private readonly ILogger<AzureAdGroupSyncService> _logger;

    public AzureAdGroupSyncService(
        ExternalAuthConfigurationService configurationService,
        IAzureAdDirectoryClient directoryClient,
        IUserRepository userRepository,
        IGroupRepository groupRepository,
        AuditLogService auditLogService,
        AzureAdGroupSyncState state,
        ILogger<AzureAdGroupSyncService> logger)
    {
        _configurationService = configurationService;
        _directoryClient = directoryClient;
        _userRepository = userRepository;
        _groupRepository = groupRepository;
        _auditLogService = auditLogService;
        _state = state;
        _logger = logger;
    }

    public async Task<IReadOnlyList<AzureAdGroupSyncResult>> SyncAsync(
        string actor,
        string? providerId = null,
        CancellationToken cancellationToken = default)
    {
        var providers = await _configurationService.GetEffectiveProvidersAsync();
        var selected = providers
            .Where(provider => provider.Enabled && provider.GroupSyncEnabled && provider.DirectorySyncEnabled)
            .Where(provider => providerId == null
                || string.Equals(provider.Id, providerId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (selected.Count == 0 && providerId != null)
        {
            throw new InvalidOperationException(
                $"Provider '{providerId}' is not enabled for directory group synchronization.");
        }

        var results = new List<AzureAdGroupSyncResult>();
        foreach (var provider in selected)
        {
            results.Add(await SyncProviderAsync(provider, actor, cancellationToken));
        }

        return results;
    }

    public Task<IReadOnlyList<AzureAdGroupSyncStatus>> GetStatusAsync() =>
        Task.FromResult(_state.GetAll());

    private async Task<AzureAdGroupSyncResult> SyncProviderAsync(
        ExternalAuthProvider provider,
        string actor,
        CancellationToken cancellationToken)
    {
        var startedUtc = DateTime.UtcNow;
        if (!_state.TryStart(provider.Id, startedUtc))
        {
            return new AzureAdGroupSyncResult(provider.Id, false, 0, 0, "Synchronization is already running.");
        }

        try
        {
            var snapshot = await _directoryClient.GetGroupMembershipsAsync(provider, cancellationToken);
            var (groupsUpdated, usersAffected) = await ApplySnapshotAsync(provider, snapshot);
            var result = new AzureAdGroupSyncResult(
                provider.Id,
                true,
                groupsUpdated,
                usersAffected,
                null);
            _state.Complete(provider.Id, result, DateTime.UtcNow);
            await _auditLogService.LogAsync(
                "DIRECTORY_SYNC",
                $"ExternalAuthProvider:{provider.Id}",
                $"Synced {groupsUpdated} groups and affected {usersAffected} users",
                true,
                actor);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Entra group synchronization failed for provider {ProviderId}", provider.Id);
            var result = new AzureAdGroupSyncResult(provider.Id, false, 0, 0, ex.Message);
            _state.Complete(provider.Id, result, DateTime.UtcNow);
            await _auditLogService.LogAsync(
                "DIRECTORY_SYNC",
                $"ExternalAuthProvider:{provider.Id}",
                ex.Message,
                false,
                actor);
            return result;
        }
    }

    private async Task<(int GroupsUpdated, int UsersAffected)> ApplySnapshotAsync(
        ExternalAuthProvider provider,
        AzureAdDirectorySnapshot snapshot)
    {
        var users = (await _userRepository.SearchAsync(string.Empty)).ToList();
        var groups = (await _groupRepository.GetAllAsync()).ToList();
        var externalPrefix = $"oidc_{provider.Id.Trim().ToLowerInvariant()}_";
        var managedNames = provider.GroupMappings
            .Select(mapping => mapping.InternalGroup)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var groupName in managedNames)
        {
            if (groups.Any(group => string.Equals(group.Name, groupName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var group = new Group
            {
                Name = groupName,
                Description = $"Managed by external provider {provider.DisplayName}"
            };
            group.Id = await _groupRepository.CreateAsync(group);
            groups.Add(group);
        }

        var desiredMemberships = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mapping in provider.GroupMappings)
        {
            if (!snapshot.GroupMembers.TryGetValue(mapping.ExternalGroup, out var directoryUsers))
            {
                continue;
            }

            if (!desiredMemberships.TryGetValue(mapping.InternalGroup, out var desired))
            {
                desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                desiredMemberships[mapping.InternalGroup] = desired;
            }

            foreach (var directoryUser in directoryUsers)
            {
                var expectedUsername = ExternalIdentity.BuildUsername(provider.Id, directoryUser.Id);
                var user = users.FirstOrDefault(candidate =>
                    string.Equals(candidate.Username, expectedUsername, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(directoryUser.Email)
                        && string.Equals(candidate.Email, directoryUser.Email, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrWhiteSpace(directoryUser.UserPrincipalName)
                        && string.Equals(candidate.Email, directoryUser.UserPrincipalName, StringComparison.OrdinalIgnoreCase)));
                if (user != null && user.Username.StartsWith(externalPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    desired.Add(user.Username);
                }
            }
        }

        var groupsUpdated = 0;
        var affectedUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups.Where(group => managedNames.Contains(group.Name)))
        {
            var before = group.Members.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var changed = false;
            var desired = desiredMemberships.GetValueOrDefault(group.Name)
                          ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var username in desired)
            {
                if (before.Add(username))
                {
                    group.Members.Add(username);
                    affectedUsers.Add(username);
                    changed = true;
                }
            }

            if (provider.RemoveUnmappedGroupMemberships)
            {
                foreach (var username in before
                             .Where(username => username.StartsWith(externalPrefix, StringComparison.OrdinalIgnoreCase)
                                                && !desired.Contains(username))
                             .ToList())
                {
                    group.Members.RemoveAll(member =>
                        string.Equals(member, username, StringComparison.OrdinalIgnoreCase));
                    affectedUsers.Add(username);
                    changed = true;
                }
            }

            if (changed)
            {
                await _groupRepository.UpdateAsync(group);
                groupsUpdated++;
            }
        }

        return (groupsUpdated, affectedUsers.Count);
    }
}
