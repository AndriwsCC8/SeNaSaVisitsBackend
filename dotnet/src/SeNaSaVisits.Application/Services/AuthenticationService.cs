using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Domain.Entities;

namespace SeNaSaVisits.Application.Services;

/// <summary>Application authentication orchestration. It does not know JWT, HTTP or SQL Server.</summary>
public sealed class AuthenticationService(
    IAuthenticationUserReader authenticationUsers,
    IUserRepository users,
    IPasswordVerifier passwordVerifier,
    IAccessTokenIssuer tokenIssuer,
    IClock clock,
    ICurrentUser currentUser,
    AuditService audit)
{
    public async Task<LoginResponse> LoginAsync(LoginRequest request, AuditContext? auditContext, CancellationToken cancellationToken)
    {
        ValidateLoginRequest(request);
        var user = await authenticationUsers.GetByUsernameAsync(request.Username, cancellationToken).ConfigureAwait(false);
        var passwordIsValid = false;
        if (user is not null && user.IsActive)
        {
            try
            {
                passwordIsValid = passwordVerifier.Verify(request.Password, user.PasswordHash);
            }
            catch
            {
                passwordIsValid = false;
            }
        }

        if (!passwordIsValid)
            throw new ApplicationAuthenticationException("Invalid credentials.");

        await audit.RecordAsync(user!.Id, "LOGIN", "User", user.Id,
            newValues: new Dictionary<string, object?>
            {
                ["user_id"] = user.Id,
                ["username"] = user.Username
            }, context: auditContext, cancellationToken: cancellationToken).ConfigureAwait(false);

        return new LoginResponse(
            tokenIssuer.IssueAccessToken(user.Id),
            "bearer",
            ToAuthenticatedUser(user, clock.UtcNow));
    }

    public async Task<LoginResponse> RenewAsync(CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        return new LoginResponse(tokenIssuer.IssueAccessToken(user.Id), "bearer", user);
    }

    public async Task<AuthenticatedUserDto> GetCurrentUserAsync(CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(currentUser.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null || !user.IsActive)
            throw new ApplicationAuthenticationException("The authenticated user could not be validated.");

        return ToAuthenticatedUser(user, clock.UtcNow);
    }

    private static void ValidateLoginRequest(LoginRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > 80 ||
            string.IsNullOrEmpty(request.Password) || request.Password.Length > 256)
            throw new ApplicationValidationException("Invalid login request.");
    }

    private static AuthenticatedUserDto ToAuthenticatedUser(User user, DateTime nowUtc)
    {
        var roles = user.UserRoles
            .Where(item => item.IsActive && item.Role is { IsActive: true })
            .Select(item => item.Role!.Code)
            .ToArray();
        var assignments = user.BranchAssignments
            .Where(item => item.IsEffectiveAt(nowUtc) && item.Branch is { IsActive: true })
            .ToArray();
        var assignment = assignments.Length == 1 ? assignments[0] : null;
        var branch = assignment?.Branch is { } currentBranch
            ? new BranchSummaryDto(currentBranch.Id, currentBranch.Code, currentBranch.Name)
            : null;
        return new AuthenticatedUserDto(user.Id, user.Username, user.FirstName, user.LastName,
            roles.FirstOrDefault(), branch);
    }
}
