using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ReportTree.Server.Tests.Security;

public class MfaIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private readonly HttpClient _client;

    public MfaIntegrationTests(TestWebApplicationFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task EnrollAndLogin_RequiresTotp_AndConsumesRecoveryCodes()
    {
        var username = $"mfa_{Guid.NewGuid():N}";
        const string password = "Password123!";
        await RegisterAsync(username, password);

        var initialLogin = await _client.PostAsJsonAsync("/api/auth/login", new { username, password });
        var token = await TokenFromResponseAsync(initialLogin);
        Assert.False(string.IsNullOrWhiteSpace(token));

        var setupResponse = await SendJsonAsync(
            HttpMethod.Post,
            "/api/profile/mfa/setup",
            token,
            new { });
        Assert.Equal(HttpStatusCode.OK, setupResponse.StatusCode);
        using var setupBody = JsonDocument.Parse(await setupResponse.Content.ReadAsStringAsync());
        var secret = setupBody.RootElement.GetProperty("secret").GetString()!;
        Assert.Contains("otpauth://totp/", setupBody.RootElement.GetProperty("provisioningUri").GetString());

        var confirmResponse = await SendJsonAsync(
            HttpMethod.Post,
            "/api/profile/mfa/confirm",
            token,
            new { code = GenerateTotp(secret) });
        Assert.Equal(HttpStatusCode.OK, confirmResponse.StatusCode);
        using var confirmBody = JsonDocument.Parse(await confirmResponse.Content.ReadAsStringAsync());
        var recoveryCodes = confirmBody.RootElement
            .GetProperty("recoveryCodes")
            .EnumerateArray()
            .Select(item => item.GetString()!)
            .ToList();
        Assert.Equal(10, recoveryCodes.Count);

        var challengedLogin = await _client.PostAsJsonAsync("/api/auth/login", new { username, password });
        using var challengeBody = JsonDocument.Parse(await challengedLogin.Content.ReadAsStringAsync());
        Assert.True(challengeBody.RootElement.GetProperty("mfaRequired").GetBoolean());
        var challenge = challengeBody.RootElement.GetProperty("mfaChallenge").GetString()!;
        Assert.Empty(await TokenFromResponseAsync(challengedLogin));

        var invalidMfa = await _client.PostAsJsonAsync("/api/auth/mfa/verify", new
        {
            challenge,
            code = "000000"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, invalidMfa.StatusCode);

        var mfaLogin = await _client.PostAsJsonAsync("/api/auth/mfa/verify", new
        {
            challenge,
            code = GenerateTotp(secret)
        });
        var mfaToken = await TokenFromResponseAsync(mfaLogin);
        Assert.False(string.IsNullOrWhiteSpace(mfaToken));

        var recoveryChallenge = await GetMfaChallengeAsync(username, password);
        var recoveryLogin = await _client.PostAsJsonAsync("/api/auth/mfa/verify", new
        {
            challenge = recoveryChallenge,
            code = recoveryCodes[0]
        });
        Assert.True(recoveryLogin.IsSuccessStatusCode);

        var replayChallenge = await GetMfaChallengeAsync(username, password);
        var replay = await _client.PostAsJsonAsync("/api/auth/mfa/verify", new
        {
            challenge = replayChallenge,
            code = recoveryCodes[0]
        });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
    }

    [Fact]
    public async Task AdminCanRequireMfaOnlyAfterEnrollment()
    {
        var username = $"adminmfa_{Guid.NewGuid():N}";
        const string password = "Password123!";
        await RegisterAsync(username, password);
        var token = await LoginAsync(username, password);

        var requireBeforeEnrollment = await SendJsonAsync(
            HttpMethod.Post,
            "/api/admin/users",
            token,
            new { username, roles = new[] { "Admin" }, mfaRequired = true });
        Assert.Equal(HttpStatusCode.BadRequest, requireBeforeEnrollment.StatusCode);

        var setupResponse = await SendJsonAsync(
            HttpMethod.Post,
            "/api/profile/mfa/setup",
            token,
            new { });
        using var setup = JsonDocument.Parse(await setupResponse.Content.ReadAsStringAsync());
        var secret = setup.RootElement.GetProperty("secret").GetString()!;
        var confirm = await SendJsonAsync(
            HttpMethod.Post,
            "/api/profile/mfa/confirm",
            token,
            new { code = GenerateTotp(secret) });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        var require = await SendJsonAsync(
            HttpMethod.Post,
            "/api/admin/mfa/require-role/Admin",
            token,
            new { });
        Assert.Equal(HttpStatusCode.OK, require.StatusCode);
        using var requireBody = JsonDocument.Parse(await require.Content.ReadAsStringAsync());
        Assert.True(requireBody.RootElement.GetProperty("updated").GetInt32() >= 1);

        var disable = await SendJsonAsync(
            HttpMethod.Post,
            "/api/profile/mfa/disable",
            token,
            new { code = GenerateTotp(secret) });
        Assert.Equal(HttpStatusCode.BadRequest, disable.StatusCode);

        var resetRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/admin/users/{Uri.EscapeDataString(username)}/mfa/reset");
        resetRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var reset = await _client.SendAsync(resetRequest);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
    }

    private async Task RegisterAsync(string username, string password)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            username,
            password,
            roles = new[] { "Admin" }
        });
        Assert.True(response.IsSuccessStatusCode);
    }

    private async Task<string> LoginAsync(string username, string password)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new { username, password });
        return await TokenFromResponseAsync(response);
    }

    private async Task<string> GetMfaChallengeAsync(string username, string password)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new { username, password });
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("mfaChallenge").GetString()!;
    }

    private async Task<HttpResponseMessage> SendJsonAsync(
        HttpMethod method,
        string uri,
        string token,
        object body)
    {
        using var request = new HttpRequestMessage(method, uri)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request);
    }

    private static async Task<string> TokenFromResponseAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.TryGetProperty("token", out var token)
            ? token.GetString() ?? string.Empty
            : string.Empty;
    }

    private static string GenerateTotp(string secret)
    {
        var counter = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        Span<byte> counterBytes = stackalloc byte[8];
        for (var index = 7; index >= 0; index--)
        {
            counterBytes[index] = (byte)(counter & 0xff);
            counter >>= 8;
        }

        using var hmac = new HMACSHA1(Base32Decode(secret));
        var hash = hmac.ComputeHash(counterBytes.ToArray());
        var offset = hash[^1] & 0x0f;
        var binary =
            ((hash[offset] & 0x7f) << 24)
            | ((hash[offset + 1] & 0xff) << 16)
            | ((hash[offset + 2] & 0xff) << 8)
            | (hash[offset + 3] & 0xff);
        return (binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static byte[] Base32Decode(string value)
    {
        var bytes = new List<byte>();
        var buffer = 0;
        var bits = 0;
        foreach (var character in value.TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | Base32Alphabet.IndexOf(character);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xff));
                bits -= 8;
            }
        }

        return bytes.ToArray();
    }
}
