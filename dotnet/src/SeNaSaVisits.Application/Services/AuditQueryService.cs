using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Application.Services;

/// <summary>Global, paginated, read-only audit query use case.</summary>
public sealed class AuditQueryService(
    IAuditReader reader,
    IPermissionEvaluator permissions,
    ICurrentUser currentUser,
    IUserRepository users)
{
    public async Task<PageResult<AuditDto>> SearchAsync(AuditSearchRequest request, CancellationToken cancellationToken)
    {
        await permissions.RequirePermissionAsync(currentUser.UserId, "VIEW_AUDIT_LOGS", null, cancellationToken).ConfigureAwait(false);
        var actor = await users.GetByIdAsync(currentUser.UserId, cancellationToken).ConfigureAwait(false);
        if (actor is not { IsActive: true } ||
            !actor.UserRoles.Any(item => item.IsActive && item.Role is { IsActive: true, Code: "SUPER_ADMIN" }))
            throw new ApplicationForbiddenException("Audit logs require the superadministrator role.");

        request.Page.Validate();
        if (request.Action?.Length > 60) throw new ApplicationValidationException("action exceeds its maximum length.");
        if (request.EntityType?.Length > 80) throw new ApplicationValidationException("entity_type exceeds its maximum length.");
        DateTime? from = request.DateFrom is null ? null : ApplicationTime.ToUtc(request.DateFrom.Value);
        DateTime? to = request.DateTo is null ? null : ApplicationTime.ToUtc(request.DateTo.Value);
        if (from is not null && to is not null && from >= to)
            throw new ApplicationValidationException("date_to must be later than date_from; the upper bound is exclusive.");

        var result = await reader.SearchAsync(new AuditSearchCriteria(request.ActorUserId,
            request.Action is "" ? null : request.Action,
            request.EntityType is "" ? null : request.EntityType, request.EntityId, request.BranchId, from, to),
            request.Page.Page, request.Page.PageSize, cancellationToken).ConfigureAwait(false);
        var items = result.Items.Select(row =>
        {
            var log = row.Log;
            return new AuditDto(log.Id, log.ActorUserId, log.Action, log.EntityType,
                log.EntityId, log.BranchId, AuditService.RedactSerialized(log.OldValues),
                AuditService.RedactSerialized(log.NewValues), log.IpAddress, log.UserAgent,
                log.CorrelationId, log.CreatedAt, row.ActorUsername, row.EntityUsername, row.ActorBranchName);
        }).ToArray();
        return new PageResult<AuditDto>(items, result.Total, request.Page.Page, request.Page.PageSize);
    }
}
