using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace ReportTree.Server.Tests;

public class PerformanceIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly HttpClient _client;

    public PerformanceIntegrationTests(TestWebApplicationFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task AdminCanReadPerformanceAndProcessMetrics()
    {
        var username = $"performance_{Guid.NewGuid():N}";
        const string password = "Password123!";
        var register = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            username,
            password,
            roles = new[] { "Admin" }
        });
        Assert.True(register.IsSuccessStatusCode);

        var login = await _client.PostAsJsonAsync("/api/auth/login", new { username, password });
        using var loginBody = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        var token = loginBody.RootElement.GetProperty("token").GetString()!;

        var performanceRequest = AuthorizedRequest("/api/admin/performance", token);
        var performance = await _client.SendAsync(performanceRequest);
        Assert.Equal(HttpStatusCode.OK, performance.StatusCode);
        using var performanceBody = JsonDocument.Parse(await performance.Content.ReadAsStringAsync());
        Assert.True(performanceBody.RootElement.GetProperty("api").GetProperty("count").GetInt32() >= 1);

        var process = await _client.SendAsync(AuthorizedRequest("/api/admin/performance/process", token));
        Assert.Equal(HttpStatusCode.OK, process.StatusCode);
        using var processBody = JsonDocument.Parse(await process.Content.ReadAsStringAsync());
        Assert.True(processBody.RootElement.GetProperty("workingSetBytes").GetInt64() > 0);
    }

    private static HttpRequestMessage AuthorizedRequest(string uri, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }
}
