using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using ReportTree.Server.DTOs;
using ReportTree.Server.Models;
using ReportTree.Server.Persistance;
using ReportTree.Server.Security;

namespace ReportTree.Server.Services;

public sealed class MfaService : IMfaService
{
    private const int ChallengeLifetimeMinutes = 5;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private readonly IUserRepository _users;
    private readonly ITokenService _tokens;
    private readonly IDataProtector _protector;
    private readonly IMemoryCache _cache;
    private readonly string _issuer;

    public MfaService(
        IUserRepository users,
        ITokenService tokens,
        IDataProtectionProvider dataProtectionProvider,
        IMemoryCache cache,
        IConfiguration configuration)
    {
        _users = users;
        _tokens = tokens;
        _protector = dataProtectionProvider.CreateProtector("PBIHoster.MFA.v1");
        _cache = cache;
        _issuer = configuration["Jwt:Issuer"] ?? "PBIHoster";
    }

    public bool IsRequired(AppUser user) => user.MfaEnabled || user.MfaRequired;

    public string CreateLoginChallenge(AppUser user)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var expires = DateTimeOffset.UtcNow.AddMinutes(ChallengeLifetimeMinutes);
        var payload = $"{id}\n{user.Username}\n{expires.UtcTicks}";
        var challenge = _protector.Protect(payload);
        _cache.Set($"mfa:challenge:{id}", user.Username, expires);
        return challenge;
    }

    public async Task<(string? Token, string? Username, string? Error)> CompleteLoginAsync(
        string challenge,
        string code)
    {
        if (!TryReadChallenge(challenge, out var id, out var username, out var expires)
            || expires <= DateTimeOffset.UtcNow
            || !_cache.TryGetValue<string>($"mfa:challenge:{id}", out var cachedUsername)
            || !string.Equals(cachedUsername, username, StringComparison.Ordinal))
        {
            return (null, null, "The MFA challenge is invalid or expired.");
        }

        var user = await _users.GetByUsernameAsync(username);
        if (user == null || !IsRequired(user))
        {
            return (null, null, "The MFA challenge is no longer valid.");
        }

        if (!await VerifyAndConsumeCodeAsync(user, code))
        {
            return (null, null, "The verification code is invalid.");
        }

        _cache.Remove($"mfa:challenge:{id}");
        user.LastLogin = DateTime.UtcNow;
        await _users.UpsertAsync(user);
        return (_tokens.Generate(user), user.Username, null);
    }

    public async Task<MfaSetupResponse> BeginEnrollmentAsync(string username)
    {
        var user = await RequireUserAsync(username);
        if (user.MfaEnabled)
        {
            throw new InvalidOperationException("MFA is already enabled.");
        }

        var secret = Base32Encode(RandomNumberGenerator.GetBytes(20));
        user.PendingMfaSecretProtected = _protector.Protect(secret);
        await _users.UpsertAsync(user);

        var account = Uri.EscapeDataString(username);
        var issuer = Uri.EscapeDataString(_issuer);
        var uri = $"otpauth://totp/{issuer}:{account}?secret={secret}&issuer={issuer}&digits=6&period=30";
        return new MfaSetupResponse(secret, uri);
    }

    public async Task<ConfirmMfaResponse> ConfirmEnrollmentAsync(string username, string code)
    {
        var user = await RequireUserAsync(username);
        if (string.IsNullOrWhiteSpace(user.PendingMfaSecretProtected))
        {
            throw new InvalidOperationException("MFA enrollment has not been started.");
        }

        var secret = _protector.Unprotect(user.PendingMfaSecretProtected);
        if (!VerifyTotp(secret, code))
        {
            throw new InvalidOperationException("The verification code is invalid.");
        }

        var recoveryCodes = Enumerable.Range(0, 10)
            .Select(_ => GenerateRecoveryCode())
            .ToList();

        user.MfaEnabled = true;
        user.MfaSecretProtected = user.PendingMfaSecretProtected;
        user.PendingMfaSecretProtected = string.Empty;
        user.MfaRecoveryCodeHashes = recoveryCodes.Select(HashRecoveryCode).ToList();
        await _users.UpsertAsync(user);
        return new ConfirmMfaResponse(recoveryCodes);
    }

    public async Task DisableAsync(string username, string code)
    {
        var user = await RequireUserAsync(username);
        if (user.MfaRequired)
        {
            throw new InvalidOperationException("MFA is required for this account by an administrator.");
        }

        if (!await VerifyAndConsumeCodeAsync(user, code))
        {
            throw new InvalidOperationException("The verification code is invalid.");
        }

        user.MfaEnabled = false;
        user.MfaSecretProtected = string.Empty;
        user.PendingMfaSecretProtected = string.Empty;
        user.MfaRecoveryCodeHashes.Clear();
        await _users.UpsertAsync(user);
    }

    public async Task<MfaStatusResponse> GetStatusAsync(string username)
    {
        var user = await RequireUserAsync(username);
        return new MfaStatusResponse(
            user.MfaEnabled,
            user.MfaRequired,
            user.MfaRecoveryCodeHashes.Count);
    }

    public async Task ResetAsync(string username)
    {
        var user = await RequireUserAsync(username);
        user.MfaEnabled = false;
        user.MfaRequired = false;
        user.MfaSecretProtected = string.Empty;
        user.PendingMfaSecretProtected = string.Empty;
        user.MfaRecoveryCodeHashes.Clear();
        await _users.UpsertAsync(user);
    }

    private async Task<bool> VerifyAndConsumeCodeAsync(AppUser user, string code)
    {
        if (!user.MfaEnabled || string.IsNullOrWhiteSpace(user.MfaSecretProtected))
        {
            return false;
        }

        var normalized = code.Trim().Replace(" ", string.Empty).ToUpperInvariant();
        if (VerifyTotp(_protector.Unprotect(user.MfaSecretProtected), normalized))
        {
            return true;
        }

        var hash = HashRecoveryCode(normalized);
        var recoveryHash = user.MfaRecoveryCodeHashes
            .FirstOrDefault(candidate => FixedTimeEquals(candidate, hash));
        if (recoveryHash == null)
        {
            return false;
        }

        user.MfaRecoveryCodeHashes.Remove(recoveryHash);
        await _users.UpsertAsync(user);
        return true;
    }

    private async Task<AppUser> RequireUserAsync(string username)
    {
        return await _users.GetByUsernameAsync(username)
               ?? throw new KeyNotFoundException("User was not found.");
    }

    private bool TryReadChallenge(
        string challenge,
        out string id,
        out string username,
        out DateTimeOffset expires)
    {
        id = string.Empty;
        username = string.Empty;
        expires = DateTimeOffset.MinValue;
        try
        {
            var payload = _protector.Unprotect(challenge).Split('\n');
            if (payload.Length != 3
                || !long.TryParse(payload[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks))
            {
                return false;
            }

            id = payload[0];
            username = payload[1];
            expires = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static bool VerifyTotp(string secret, string code)
    {
        if (!int.TryParse(code, out _))
        {
            return false;
        }

        var counter = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        for (var offset = -1; offset <= 1; offset++)
        {
            if (GenerateTotp(secret, counter + offset) == code)
            {
                return true;
            }
        }

        return false;
    }

    private static string GenerateTotp(string secret, long counter)
    {
        var key = Base32Decode(secret);
        Span<byte> counterBytes = stackalloc byte[8];
        for (var index = 7; index >= 0; index--)
        {
            counterBytes[index] = (byte)(counter & 0xff);
            counter >>= 8;
        }

        using var hmac = new HMACSHA1(key);
        var hash = hmac.ComputeHash(counterBytes.ToArray());
        var offset = hash[^1] & 0x0f;
        var binary =
            ((hash[offset] & 0x7f) << 24)
            | ((hash[offset + 1] & 0xff) << 16)
            | ((hash[offset + 2] & 0xff) << 8)
            | (hash[offset + 3] & 0xff);
        return (binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static string GenerateRecoveryCode()
    {
        var value = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        return $"{value[..4]}-{value.Substring(4, 4)}-{value.Substring(8, 4)}-{value[12..]}";
    }

    private static string HashRecoveryCode(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            code.Trim().Replace("-", string.Empty).ToUpperInvariant())));

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Convert.FromHexString(left);
        var rightBytes = Convert.FromHexString(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static string Base32Encode(byte[] bytes)
    {
        var result = new StringBuilder((bytes.Length * 8 + 4) / 5);
        int buffer = 0;
        var bits = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                result.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            result.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return result.ToString();
    }

    private static byte[] Base32Decode(string value)
    {
        var bytes = new List<byte>(value.Length * 5 / 8);
        var buffer = 0;
        var bits = 0;
        foreach (var character in value.TrimEnd('=').ToUpperInvariant())
        {
            var index = Base32Alphabet.IndexOf(character);
            if (index < 0)
            {
                throw new FormatException("Invalid Base32 secret.");
            }

            buffer = (buffer << 5) | index;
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
