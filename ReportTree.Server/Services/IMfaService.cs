using ReportTree.Server.DTOs;
using ReportTree.Server.Models;

namespace ReportTree.Server.Services;

public interface IMfaService
{
    bool IsRequired(AppUser user);
    string CreateLoginChallenge(AppUser user);
    Task<(string? Token, string? Username, string? Error)> CompleteLoginAsync(
        string challenge,
        string code);
    Task<MfaSetupResponse> BeginEnrollmentAsync(string username);
    Task<ConfirmMfaResponse> ConfirmEnrollmentAsync(string username, string code);
    Task DisableAsync(string username, string code);
    Task<MfaStatusResponse> GetStatusAsync(string username);
    Task ResetAsync(string username);
}
