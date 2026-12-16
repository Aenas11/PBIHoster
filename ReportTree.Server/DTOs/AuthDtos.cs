using System.ComponentModel.DataAnnotations;

namespace ReportTree.Server.DTOs;

public record RegisterRequest(
    [Required, MinLength(3, ErrorMessage = "Username must be at least 3 characters long")]
    string Username,
    
    [Required, MinLength(8, ErrorMessage = "Password must be at least 8 characters long")]
    string Password,
    
    IEnumerable<string>? Roles
);

public record LoginRequest(
    [Required]
    string Username,
    
    [Required]
    string Password
);

public record LoginResponse(string? Token, string? MfaChallenge = null, bool MfaRequired = false);

/// <summary>Payload for completing a pending MFA login challenge.</summary>
public sealed record MfaLoginRequest
{
    [Required]
    public required string Challenge { get; init; }

    [Required]
    public required string Code { get; init; }
}

/// <summary>Response containing a completed MFA login token.</summary>
public sealed record MfaLoginResponse(string Token);

public record ExternalAuthProviderSummaryResponse(
    string Id,
    string DisplayName,
    string Scheme
);
