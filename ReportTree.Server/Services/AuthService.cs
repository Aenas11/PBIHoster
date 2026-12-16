using ReportTree.Server.Models;
using ReportTree.Server.Persistance;
using ReportTree.Server.Security;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace ReportTree.Server.Services;

public class AuthService
{
    private readonly IUserRepository _repo;
    private readonly ITokenService _tokenService;
    private readonly ILoginAttemptRepository _loginAttemptRepo;
    private readonly PasswordValidator _passwordValidator;
    private readonly PasswordPolicy _passwordPolicy;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ExternalGroupSyncService _externalGroupSyncService;
    private readonly ExternalRoleMappingService _externalRoleMappingService;
    private readonly IMfaService _mfaService;

    public AuthService(
        IUserRepository repo, 
        ITokenService tokenService,
        ILoginAttemptRepository loginAttemptRepo,
        PasswordValidator passwordValidator,
        PasswordPolicy passwordPolicy,
        IHttpContextAccessor httpContextAccessor,
        ExternalGroupSyncService externalGroupSyncService,
        ExternalRoleMappingService externalRoleMappingService,
        IMfaService mfaService)
    {
        _repo = repo;
        _tokenService = tokenService;
        _loginAttemptRepo = loginAttemptRepo;
        _passwordValidator = passwordValidator;
        _passwordPolicy = passwordPolicy;
        _httpContextAccessor = httpContextAccessor;
        _externalGroupSyncService = externalGroupSyncService;
        _externalRoleMappingService = externalRoleMappingService;
        _mfaService = mfaService;
    }

    public async Task<(bool Success, List<string> Errors)> RegisterAsync(string username, string password, List<string> roles)
    {
        // Validate password
        var (isValid, errors) = _passwordValidator.Validate(password);
        if (!isValid)
        {
            return (false, errors);
        }

        // Check if this is the first user
        var userCount = await _repo.CountAsync();
        if (userCount == 0)
        {
            if (!roles.Contains("Admin"))
            {
                roles.Add("Admin");
            }
        }

        var passwordHash = BCrypt.Net.BCrypt.HashPassword(password);
        var user = new AppUser 
        { 
            Username = username, 
            PasswordHash = passwordHash, 
            Roles = roles,
            CreatedAt = DateTime.UtcNow
        };
        await _repo.UpsertAsync(user);
        return (true, new List<string>());
    }

    public async Task<AuthenticationResult> LoginAsync(string username, string password)
    {
        var ipAddress = _httpContextAccessor.HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "Unknown";

        // Check if account is locked
        var lockout = await _loginAttemptRepo.GetLockoutAsync(username);
        if (lockout != null && lockout.LockedUntil > DateTime.UtcNow)
        {
            await _loginAttemptRepo.AddAttemptAsync(new LoginAttempt
            {
                Username = username,
                IpAddress = ipAddress,
                Success = false,
                FailureReason = "Account locked"
            });
            
            var remainingMinutes = (int)(lockout.LockedUntil - DateTime.UtcNow).TotalMinutes;
            return AuthenticationResult.Fail($"Account is locked. Try again in {remainingMinutes} minutes.");
        }

        var user = await _repo.GetByUsernameAsync(username);
        if (user == null || !BCrypt.Net.BCrypt.Verify(password, user.PasswordHash))
        {
            // Record failed attempt
            await _loginAttemptRepo.AddAttemptAsync(new LoginAttempt
            {
                Username = username,
                IpAddress = ipAddress,
                Success = false,
                FailureReason = "Invalid credentials"
            });

            // Check if we need to lock the account
            var recentAttempts = await _loginAttemptRepo.GetRecentAttemptsAsync(
                username, 
                TimeSpan.FromMinutes(_passwordPolicy.LockoutMinutes)
            );
            var failedCount = recentAttempts.Count(a => !a.Success);

            if (failedCount >= _passwordPolicy.MaxFailedAccessAttempts)
            {
                await _loginAttemptRepo.UpsertLockoutAsync(new AccountLockout
                {
                    Username = username,
                    LockedUntil = DateTime.UtcNow.AddMinutes(_passwordPolicy.LockoutMinutes),
                    FailedAttempts = failedCount,
                    LastAttempt = DateTime.UtcNow
                });
                return AuthenticationResult.Fail($"Too many failed attempts. Account locked for {_passwordPolicy.LockoutMinutes} minutes.");
            }

            return AuthenticationResult.Fail("Invalid username or password");
        }

        // Successful login - record and clear lockout
        await _loginAttemptRepo.AddAttemptAsync(new LoginAttempt
        {
            Username = username,
            IpAddress = ipAddress,
            Success = true
        });
        await _loginAttemptRepo.RemoveLockoutAsync(username);
        
        if (_mfaService.IsRequired(user))
        {
            return AuthenticationResult.RequireMfa(_mfaService.CreateLoginChallenge(user));
        }

        user.LastLogin = DateTime.UtcNow;
        await _repo.UpsertAsync(user);
        return AuthenticationResult.Succeed(_tokenService.Generate(user));
    }

    public async Task<AuthenticationResult> LoginExternalAsync(
        ExternalAuthProvider provider,
        ClaimsPrincipal principal)
    {
        var subject = principal.FindFirstValue("sub")?.Trim();
        if (string.IsNullOrWhiteSpace(subject))
        {
            return AuthenticationResult.Fail("External identity is missing subject claim");
        }

        var normalizedProviderId = provider.Id.Trim().ToLowerInvariant();
        var username = ExternalIdentity.BuildUsername(normalizedProviderId, subject);
        var user = await _repo.GetByUsernameAsync(username);

        var resolvedRoles = _externalRoleMappingService.ResolveRoles(provider, principal);

        if (user == null)
        {
            var email = principal.FindFirstValue(ClaimTypes.Email)
                ?? principal.FindFirstValue("email")
                ?? principal.FindFirstValue("preferred_username")
                ?? principal.FindFirstValue("upn")
                ?? string.Empty;

            user = new AppUser
            {
                Username = username,
                Email = email,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString("N")),
                Roles = resolvedRoles,
                CreatedAt = DateTime.UtcNow
            };
        }
        else
        {
            var email = principal.FindFirstValue(ClaimTypes.Email)
                ?? principal.FindFirstValue("email")
                ?? principal.FindFirstValue("preferred_username")
                ?? principal.FindFirstValue("upn")
                ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(email))
            {
                user.Email = email;
            }

            if (provider.RoleSyncEnabled)
            {
                user.Roles = resolvedRoles;
            }

            if (user.Roles.Count == 0)
            {
                user.Roles.Add("Viewer");
            }

        }

        await _repo.UpsertAsync(user);
        await _externalGroupSyncService.SyncMembershipsAsync(user.Username, provider, principal);
        if (_mfaService.IsRequired(user))
        {
            return AuthenticationResult.RequireMfa(_mfaService.CreateLoginChallenge(user));
        }

        user.LastLogin = DateTime.UtcNow;
        await _repo.UpsertAsync(user);
        return AuthenticationResult.Succeed(_tokenService.Generate(user));
    }

    public async Task<(bool Success, List<string> Errors)> ChangePasswordAsync(string username, string currentPassword, string newPassword)
    {
        var user = await _repo.GetByUsernameAsync(username);
        if (user == null || !BCrypt.Net.BCrypt.Verify(currentPassword, user.PasswordHash))
        {
            return (false, new List<string> { "Current password is incorrect" });
        }

        // Validate new password
        var (isValid, errors) = _passwordValidator.Validate(newPassword);
        if (!isValid)
        {
            return (false, errors);
        }

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
        await _repo.UpsertAsync(user);
        return (true, new List<string>());
    }

    public async Task<bool> UpdateProfileAsync(string username, string email)
    {
        var user = await _repo.GetByUsernameAsync(username);
        if (user == null)
        {
            return false;
        }

        user.Email = email;
        await _repo.UpsertAsync(user);
        return true;
    }

    public async Task<AppUser?> GetUserAsync(string username)
    {
        return await _repo.GetByUsernameAsync(username);
    }

    public async Task UpdateUserAsync(AppUser user)
    {
        await _repo.UpsertAsync(user);
    }
}

public sealed record AuthenticationResult(
    string? Token,
    string? MfaChallenge,
    string? ErrorMessage)
{
    public static AuthenticationResult Succeed(string token) => new(token, null, null);

    public static AuthenticationResult RequireMfa(string challenge) =>
        new(null, challenge, null);

    public static AuthenticationResult Fail(string error) => new(null, null, error);
}
