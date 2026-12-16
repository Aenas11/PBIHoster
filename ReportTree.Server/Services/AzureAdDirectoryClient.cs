using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Identity.Client;
using ReportTree.Server.Models;

namespace ReportTree.Server.Services;

public sealed record AzureAdDirectoryUser(string Id, string? Email, string? UserPrincipalName);

public sealed record AzureAdDirectorySnapshot(
    IReadOnlyDictionary<string, IReadOnlyList<AzureAdDirectoryUser>> GroupMembers);

public interface IAzureAdDirectoryClient
{
    Task<AzureAdDirectorySnapshot> GetGroupMembershipsAsync(
        ExternalAuthProvider provider,
        CancellationToken cancellationToken);
}

public class AzureAdDirectoryClient : IAzureAdDirectoryClient
{
    private readonly HttpClient _httpClient;

    public AzureAdDirectoryClient(IHttpClientFactory httpClientFactory)
    {
        _httpClient = httpClientFactory.CreateClient(nameof(AzureAdDirectoryClient));
    }

    public async Task<AzureAdDirectorySnapshot> GetGroupMembershipsAsync(
        ExternalAuthProvider provider,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(provider.ClientSecret))
        {
            throw new InvalidOperationException(
                $"External provider '{provider.Id}' requires a client secret for directory synchronization.");
        }

        var client = ConfidentialClientApplicationBuilder
            .Create(provider.ClientId)
            .WithClientSecret(provider.ClientSecret)
            .WithAuthority(provider.Authority)
            .Build();

        var token = await client
            .AcquireTokenForClient(new[] { "https://graph.microsoft.com/.default" })
            .ExecuteAsync(cancellationToken);

        var memberships = new Dictionary<string, IReadOnlyList<AzureAdDirectoryUser>>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var mapping in provider.GroupMappings)
        {
            var groupId = await ResolveGroupIdAsync(mapping.ExternalGroup, token.AccessToken, cancellationToken);
            if (groupId == null)
            {
                memberships[mapping.ExternalGroup] = Array.Empty<AzureAdDirectoryUser>();
                continue;
            }

            memberships[mapping.ExternalGroup] =
                await GetGroupMembersAsync(groupId, token.AccessToken, cancellationToken);
        }

        return new AzureAdDirectorySnapshot(memberships);
    }

    private async Task<string?> ResolveGroupIdAsync(
        string externalGroup,
        string accessToken,
        CancellationToken cancellationToken)
    {
        if (Guid.TryParse(externalGroup, out _))
        {
            return externalGroup;
        }

        var filter = $"displayName eq '{EscapeODataString(externalGroup)}'";
        var uri =
            $"https://graph.microsoft.com/v1.0/groups?$select=id,displayName&$filter={Uri.EscapeDataString(filter)}";
        using var document = await GetJsonAsync(uri, accessToken, cancellationToken);
        var values = document.RootElement.GetProperty("value");
        return values.EnumerateArray()
            .Select(item => item.GetProperty("id").GetString())
            .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
    }

    private async Task<IReadOnlyList<AzureAdDirectoryUser>> GetGroupMembersAsync(
        string groupId,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var users = new List<AzureAdDirectoryUser>();
        var nextLink =
            $"https://graph.microsoft.com/v1.0/groups/{Uri.EscapeDataString(groupId)}/transitiveMembers/microsoft.graph.user"
            + "?$select=id,mail,userPrincipalName&$top=999";

        while (!string.IsNullOrWhiteSpace(nextLink))
        {
            using var document = await GetJsonAsync(nextLink, accessToken, cancellationToken);
            foreach (var item in document.RootElement.GetProperty("value").EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idProperty) ? idProperty.GetString() : null;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                users.Add(new AzureAdDirectoryUser(
                    id,
                    GetString(item, "mail"),
                    GetString(item, "userPrincipalName")));
            }

            nextLink = GetString(document.RootElement, "@odata.nextLink");
        }

        return users;
    }

    private async Task<JsonDocument> GetJsonAsync(
        string uri,
        string accessToken,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static string EscapeODataString(string value) => value.Replace("'", "''");

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}
