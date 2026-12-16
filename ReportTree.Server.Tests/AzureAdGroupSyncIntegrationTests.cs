using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ReportTree.Server.Models;
using ReportTree.Server.Security;
using ReportTree.Server.Services;
using Xunit;

namespace ReportTree.Server.Tests;

public class AzureAdGroupSyncIntegrationTests : IClassFixture<AzureAdGroupSyncWebApplicationFactory>
{
    private readonly AzureAdGroupSyncWebApplicationFactory _factory;

    public AzureAdGroupSyncIntegrationTests(AzureAdGroupSyncWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ManualSync_ReconcilesMappedGroupMemberships()
    {
        using var client = _factory.CreateClient();
        var adminToken = await RegisterAndLoginAsync(client, "syncadmin", "Password123!");
        var externalUsername = ExternalIdentity.BuildUsername("entra", "entra-user-1");

        using var userRequest = new HttpRequestMessage(HttpMethod.Post, "/api/admin/users");
        userRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        userRequest.Content = JsonContent.Create(new
        {
            username = externalUsername,
            roles = new[] { "Viewer" }
        });
        var userResponse = await client.SendAsync(userRequest);
        Assert.Equal(HttpStatusCode.OK, userResponse.StatusCode);

        using var settingsRequest = new HttpRequestMessage(
            HttpMethod.Put,
            "/api/settings/external-auth/providers");
        settingsRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        settingsRequest.Content = JsonContent.Create(new
        {
            providers = new[]
            {
                new
                {
                    providerId = "entra",
                    defaultRole = "Viewer",
                    groupSyncEnabled = true,
                    directorySyncEnabled = true,
                    directorySyncIntervalMinutes = 1440,
                    groupClaimType = "groups",
                    removeUnmappedGroupMemberships = true,
                    groupMappings = new[]
                    {
                        new { externalGroup = "entra-group-id", internalGroup = "Sales" }
                    },
                    roleSyncEnabled = false,
                    roleClaimType = "roles",
                    roleMappings = Array.Empty<object>()
                }
            }
        });
        var settingsResponse = await client.SendAsync(settingsRequest);
        Assert.Equal(HttpStatusCode.OK, settingsResponse.StatusCode);

        _factory.DirectoryClient.SetMembers("entra-group-id",
            new AzureAdDirectoryUser("entra-user-1", "member@example.com", "member@example.com"));
        var addResponse = await SendAuthenticatedAsync(
            client,
            HttpMethod.Post,
            "/api/admin/directory-sync?providerId=entra",
            adminToken);
        Assert.True(
            addResponse.IsSuccessStatusCode,
            await addResponse.Content.ReadAsStringAsync());

        var groups = await adminJsonAsync<List<Group>>(client, "/api/admin/groups", adminToken);
        var sales = Assert.Single(groups, group => group.Name == "Sales");
        Assert.Contains(externalUsername, sales.Members);

        _factory.DirectoryClient.SetMembers("entra-group-id");
        var removeResponse = await SendAuthenticatedAsync(
            client,
            HttpMethod.Post,
            "/api/admin/directory-sync?providerId=entra",
            adminToken);
        Assert.Equal(HttpStatusCode.OK, removeResponse.StatusCode);

        groups = await adminJsonAsync<List<Group>>(client, "/api/admin/groups", adminToken);
        sales = Assert.Single(groups, group => group.Name == "Sales");
        Assert.DoesNotContain(externalUsername, sales.Members);

        var status = await adminJsonAsync<List<JsonElement>>(
            client,
            "/api/admin/directory-sync/status",
            adminToken);
        Assert.Contains(status, item =>
            item.GetProperty("providerId").GetString() == "entra"
            && item.GetProperty("running").GetBoolean() == false
            && item.GetProperty("lastError").ValueKind == JsonValueKind.Null);
    }

    private static async Task<string> RegisterAndLoginAsync(HttpClient client, string username, string password)
    {
        var register = await client.PostAsJsonAsync("/api/auth/register", new
        {
            username,
            password,
            roles = new[] { "Admin" }
        });
        Assert.True(register.IsSuccessStatusCode);

        var login = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        Assert.True(login.IsSuccessStatusCode);
        using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("token").GetString() ?? string.Empty;
    }

    private static async Task<HttpResponseMessage> SendAuthenticatedAsync(
        HttpClient client,
        HttpMethod method,
        string uri,
        string token)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<T> adminJsonAsync<T>(HttpClient client, string uri, string token)
    {
        using var response = await SendAuthenticatedAsync(client, HttpMethod.Get, uri, token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}

public sealed class AzureAdGroupSyncWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(),
        $"reporttree-directory-sync-{Guid.NewGuid():N}.db");

    public FakeAzureAdDirectoryClient DirectoryClient { get; } = new();

    public AzureAdGroupSyncWebApplicationFactory()
    {
        Environment.SetEnvironmentVariable("Jwt__Key", "test-signing-key-value-that-is-long-enough-123");
        Environment.SetEnvironmentVariable("Jwt__Issuer", "ReportTree-Test");
        Environment.SetEnvironmentVariable("PowerBI__TenantId", "test-tenant");
        Environment.SetEnvironmentVariable("PowerBI__ClientId", "test-client");
        Environment.SetEnvironmentVariable("PowerBI__ClientSecret", "test-secret");
        Environment.SetEnvironmentVariable("PowerBI__AuthType", "ClientSecret");
        Environment.SetEnvironmentVariable("Security__RateLimitPolicy__Enabled", "false");
        Environment.SetEnvironmentVariable("Security__CorsPolicy__AllowedOrigins__0", "https://reports.example.com");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LiteDb:ConnectionString"] = $"Filename={_dbPath};Connection=shared",
                ["Security:ExternalAuth:Enabled"] = "true",
                ["Security:ExternalAuth:Providers:0:Id"] = "entra",
                ["Security:ExternalAuth:Providers:0:DisplayName"] = "Microsoft Entra ID",
                ["Security:ExternalAuth:Providers:0:Enabled"] = "true",
                ["Security:ExternalAuth:Providers:0:Authority"] = "https://login.microsoftonline.com/test-tenant/v2.0",
                ["Security:ExternalAuth:Providers:0:ClientId"] = "test-client",
                ["Security:ExternalAuth:Providers:0:ClientSecret"] = "test-secret",
                ["Security:ExternalAuth:Providers:0:DefaultRole"] = "Viewer",
                ["Security:ExternalAuth:Providers:0:GroupSyncEnabled"] = "true",
                ["Security:ExternalAuth:Providers:0:DirectorySyncEnabled"] = "true",
                ["Security:ExternalAuth:Providers:0:DirectorySyncIntervalMinutes"] = "1440",
                ["Security:ExternalAuth:Providers:0:GroupMappings:0:ExternalGroup"] = "entra-group-id",
                ["Security:ExternalAuth:Providers:0:GroupMappings:0:InternalGroup"] = "Sales",
                ["Security:ExternalAuth:Providers:0:Scopes:0"] = "openid",
                ["Security:ExternalAuth:Providers:0:Scopes:1"] = "profile",
                ["Security:ExternalAuth:Providers:0:Scopes:2"] = "email"
            });
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IAzureAdDirectoryClient>();
            services.AddSingleton<IAzureAdDirectoryClient>(DirectoryClient);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }
}

public sealed class FakeAzureAdDirectoryClient : IAzureAdDirectoryClient
{
    private readonly Dictionary<string, IReadOnlyList<AzureAdDirectoryUser>> _members =
        new(StringComparer.OrdinalIgnoreCase);

    public void SetMembers(string groupId, params AzureAdDirectoryUser[] members)
    {
        _members[groupId] = members;
    }

    public Task<AzureAdDirectorySnapshot> GetGroupMembershipsAsync(
        ExternalAuthProvider provider,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(new AzureAdDirectorySnapshot(_members));
    }
}
