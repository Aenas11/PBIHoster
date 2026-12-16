using System.ComponentModel.DataAnnotations;

namespace ReportTree.Server.DTOs;

/// <summary>The current MFA state for the authenticated user.</summary>
public sealed record MfaStatusResponse(
    bool Enabled,
    bool Required,
    int RecoveryCodesRemaining);

/// <summary>TOTP enrollment data for the authenticated user.</summary>
public sealed record MfaSetupResponse(
    string Secret,
    string ProvisioningUri);

/// <summary>Payload used to confirm MFA enrollment.</summary>
public sealed record ConfirmMfaRequest
{
    [Required]
    [StringLength(20, MinimumLength = 6)]
    public required string Code { get; init; }
}

/// <summary>Recovery codes returned once after MFA enrollment.</summary>
public sealed record ConfirmMfaResponse(IReadOnlyList<string> RecoveryCodes);

/// <summary>Payload used to disable MFA.</summary>
public sealed record DisableMfaRequest
{
    [Required]
    public required string Code { get; init; }
}
