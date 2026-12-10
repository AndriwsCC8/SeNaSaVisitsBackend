using System.Globalization;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Validators;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.Application.Services;

/// <summary>All visit reads/writes are scoped to the current branch resolved from trusted identity.</summary>
public sealed class VisitManagementService(
    IVisitRepository visits,
    IVisitReferenceReader references,
    ICurrentUser currentUser,
    IPermissionEvaluator permissions,
    BranchAccessService branchAccess,
    IClock clock,
    ITransactionRunner transactions,
    AuditService audit)
{
    private static readonly string[] PhysicalBadgeNumbers = Enumerable.Range(1, 50)
        .Select(number => "V-" + number.ToString("D3", CultureInfo.InvariantCulture)).ToArray();

    public async Task<IReadOnlyList<string>> GetAvailableBadgesAsync(CancellationToken cancellationToken, long? assertedBranchId = null)
    {
        var context = await branchAccess.RequireCurrentContextAsync(currentUser.UserId, cancellationToken, assertedBranchId).ConfigureAwait(false);
        await permissions.RequirePermissionAsync(currentUser.UserId, "CREATE_VISIT", context.BranchId, cancellationToken).ConfigureAwait(false);
        var reserved = await visits.GetReservedBadgeNumbersAsync(context.BranchId, cancellationToken).ConfigureAwait(false);
        return PhysicalBadgeNumbers.Except(reserved, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<PageResult<VisitDto>> SearchAsync(VisitSearchRequest request, CancellationToken cancellationToken, long? assertedBranchId = null)
    {
        request.Page.Validate();
        InputValidators.MaxLength(request.Search, 100, "search");
        InputValidators.MaxLength(request.BadgeNumber, 50, "badge_number");
        var context = await branchAccess.RequireCurrentContextAsync(currentUser.UserId, cancellationToken, assertedBranchId).ConfigureAwait(false);
        await permissions.RequirePermissionAsync(currentUser.UserId, "VIEW_VISITS", context.BranchId, cancellationToken).ConfigureAwait(false);
        DateTime? from = request.DateFrom is null ? null : ApplicationTime.ToUtc(request.DateFrom.Value);
        DateTime? to = request.DateTo is null ? null : ApplicationTime.ToUtc(request.DateTo.Value);
        ValidateDateRange(from, to);
        if (request.Status is not null && request.Status is not ("ACTIVE" or "COMPLETED" or "CANCELLED"))
            throw new ApplicationValidationException("The visit status is invalid.");
        var result = await visits.SearchInBranchAsync(new VisitSearchCriteria(context.BranchId, request.Status,
            request.VisitorId, request.ReasonId, from, to, request.Search, NormalizeOptional(request.BadgeNumber)), request.Page.Page,
            request.Page.PageSize, cancellationToken).ConfigureAwait(false);
        return new PageResult<VisitDto>(result.Items.Select(VisitDtoMapper.ToDto).ToArray(), result.Total,
            request.Page.Page, request.Page.PageSize);
    }

    public async Task<ContractorBadgeDto> LookupContractorBadgeAsync(string badgeNumber, CancellationToken cancellationToken,
        long? assertedBranchId = null)
    {
        InputValidators.RequiredText(badgeNumber, "badge_number", 50);
        var result = await SearchAsync(new VisitSearchRequest(new PageRequest(1, 1), BadgeNumber: badgeNumber),
            cancellationToken, assertedBranchId).ConfigureAwait(false);
        var visit = result.Items.FirstOrDefault();
        if (visit?.RegistrationDetails is not { } details ||
            (details.VisitorTypeCode is not ("CONTRATISTA" or "CONTRATISTA_PERMANENTE") &&
             details.VisitorType is not ("Contratista" or "Contratista permanente")))
            return new ContractorBadgeDto("NOT_FOUND", null);

        if (visit.Status != "ACTIVE")
            return new ContractorBadgeDto("CLOSED", visit);

        var now = Now();
        var expired = details.ExpectedEndDate is { } endDate
            ? endDate < DateOnly.FromDateTime(now.AddHours(-4))
            : details.EstimatedMinutes is not { } minutes || (now - visit.EntryAt).TotalMinutes >= minutes;
        return new ContractorBadgeDto(expired ? "EXPIRED" : "VALID", visit);
    }

    public async Task<VisitDto> GetAsync(long visitId, CancellationToken cancellationToken, long? assertedBranchId = null)
    {
        var context = await branchAccess.RequireCurrentContextAsync(currentUser.UserId, cancellationToken, assertedBranchId).ConfigureAwait(false);
        await permissions.RequirePermissionAsync(currentUser.UserId, "VIEW_VISITS", context.BranchId, cancellationToken).ConfigureAwait(false);
        return VisitDtoMapper.ToDto(await GetVisit(visitId, context.BranchId, cancellationToken).ConfigureAwait(false));
    }

    public async Task<VisitDto> CreateAsync(VisitCreateRequest request, AuditContext? auditContext, CancellationToken cancellationToken, long? assertedBranchId = null)
    {
        var context = await branchAccess.RequireCurrentContextAsync(currentUser.UserId, cancellationToken, assertedBranchId).ConfigureAwait(false);
        await permissions.RequirePermissionAsync(currentUser.UserId, "CREATE_VISIT", context.BranchId, cancellationToken).ConfigureAwait(false);
        var visitor = await references.GetVisitorAsync(request.VisitorId, cancellationToken).ConfigureAwait(false)
            ?? throw new ApplicationNotFoundException("The requested visitor does not exist.");
        if (!visitor.IsActive)
        {
            await audit.RecordAsync(currentUser.UserId, "BLOCKED_VISITOR_ENTRY", "Visitor", visitor.Id, context.BranchId,
                context: auditContext, cancellationToken: cancellationToken).ConfigureAwait(false);
            throw new ApplicationValidationException("The requested visitor is inactive.");
        }
        var reason = await references.GetReasonAsync(request.ReasonId, cancellationToken).ConfigureAwait(false)
            ?? throw new ApplicationNotFoundException("The requested visit reason does not exist.");
        if (!reason.IsActive) throw new ApplicationValidationException("The requested visit reason is inactive.");
        ValidateCreate(request);
        var now = Now();
        var visit = new Visit
        {
            VisitorId = request.VisitorId,
            Visitor = visitor,
            BranchId = context.BranchId,
            Branch = await ResolveBranch(context.BranchId, cancellationToken).ConfigureAwait(false),
            RegisteredByUserId = currentUser.UserId,
            RegisteredBy = await ResolveUser(currentUser.UserId, cancellationToken).ConfigureAwait(false),
            EntryAt = request.EntryAt is null ? now : ApplicationTime.ToUtc(request.EntryAt.Value),
            ReasonId = request.ReasonId,
            Reason = reason,
            Destination = NormalizeOptional(request.Destination),
            VisitedPerson = NormalizeOptional(request.VisitedPerson),
            Notes = NormalizeOptional(request.Notes),
            RegistrationDetails = ValidateRegistration(request, visitor.VisitorType, reason, now),
            CreatedAt = now,
            UpdatedAt = now
        };
        visit.BadgeReturnPending = visit.RegistrationDetails?.BadgeNumber is not null;
        visit.Validate();
        await transactions.ExecuteAsync(async ct =>
        {
            await visits.AddAsync(visit, ct).ConfigureAwait(false);
            await audit.RecordAsync(currentUser.UserId, "CREATE_VISIT", "Visit", visit.Id, context.BranchId,
                newValues: new Dictionary<string, object?>
                {
                    ["visit_id"] = visit.Id, ["visitor_id"] = visit.VisitorId, ["branch_id"] = visit.BranchId,
                    ["reason_id"] = visit.ReasonId, ["entry_at"] = visit.EntryAt, ["destination"] = visit.Destination
                }, context: auditContext, cancellationToken: ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return VisitDtoMapper.ToDto(await GetVisit(visit.Id, context.BranchId, cancellationToken).ConfigureAwait(false));
    }

    private static VisitRegistrationDetails? ValidateRegistration(VisitCreateRequest request, VisitorType? type, VisitReason reason, DateTime now)
    {
        if (request.RegistrationDetails is not { } details) return null;
        InputValidators.RequiredText(details.BadgeNumber, "badge_number", 5);
        var badge = details.BadgeNumber!.Trim().ToUpperInvariant();
        if (!PhysicalBadgeNumbers.Contains(badge, StringComparer.Ordinal))
            throw new ApplicationValidationException("Badge number must be between V-001 and V-050.");
        InputValidators.RequiredText(details.Department, "department", 150);
        InputValidators.RequiredText(details.Floor, "floor", 50);
        InputValidators.RequiredText(request.VisitedPerson, "visited_person", 200);
        InputValidators.MaxLength(details.Management, 150, "management");
        InputValidators.MaxLength(details.ReasonDetail, 300, "reason_detail");
        if (reason.Code == "OTRO")
            InputValidators.RequiredText(details.ReasonDetail, "reason_detail", 300);
        if (type is null || !type.IsActive)
            throw new ApplicationValidationException("The visitor must have an active visitor type.");

        if (type.Code == "CONTRATISTA_PERMANENTE")
        {
            if (details.ExpectedEndDate is null || details.ExpectedEndDate < DateOnly.FromDateTime(now.AddHours(-4)) || details.EstimatedMinutes is not null)
                throw new ApplicationValidationException("Permanent contractors require a valid expected end date.");
        }
        else if (details.EstimatedMinutes is null or < 1 or > 1440 || details.ExpectedEndDate is not null)
        {
            throw new ApplicationValidationException("An estimated duration between 1 and 1440 minutes is required.");
        }

        if (details.Equipment is null || details.Equipment.Count > 7)
            throw new ApplicationValidationException("Invalid equipment list.");
        var equipmentTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var equipment in details.Equipment)
        {
            if (equipment is null || equipment.Type is not ("Laptop" or "Proyector" or "Tablet" or "Cámara Fotográfica" or "Disco Duro Externo" or "Herramientas" or "Otro")
                || !equipmentTypes.Add(equipment.Type))
                throw new ApplicationValidationException("Invalid or duplicate equipment type.");
            InputValidators.MaxLength(equipment.Brand, 100, "brand");
            InputValidators.MaxLength(equipment.Model, 100, "model");
            InputValidators.MaxLength(equipment.Serial, 100, "serial");
            InputValidators.MaxLength(equipment.Description, 300, "description");
            if (equipment.Type == "Otro")
                InputValidators.RequiredText(equipment.Description, "description", 300);
            else if (equipment.Type != "Herramientas")
            {
                InputValidators.RequiredText(equipment.Brand, "brand", 100);
                InputValidators.RequiredText(equipment.Model, "model", 100);
                InputValidators.RequiredText(equipment.Serial, "serial", 100);
            }
        }
        return details with { BadgeNumber = badge, VisitorType = type.Name, VisitorTypeCode = type.Code };
    }

    public async Task<VisitDto> UpdateAsync(long visitId, VisitUpdateRequest request,
        AuditContext? auditContext, CancellationToken cancellationToken, long? assertedBranchId = null)
    {
        var context = await branchAccess.RequireCurrentContextAsync(currentUser.UserId, cancellationToken, assertedBranchId).ConfigureAwait(false);
        await permissions.RequirePermissionAsync(currentUser.UserId, "UPDATE_VISIT", context.BranchId, cancellationToken).ConfigureAwait(false);
        var savedVisit = await transactions.ExecuteWithTransactionAsync(async (transaction, ct) =>
        {
            var visit = await GetVisitForUpdate(visitId, context.BranchId, transaction, ct).ConfigureAwait(false);
            await permissions.RequirePermissionAsync(currentUser.UserId, "UPDATE_VISIT", visit.BranchId, ct).ConfigureAwait(false);
            if (visit.Status != VisitStatus.Active) throw new ApplicationConflictException("Only active visits can be modified.");
            var expectedStatus = visit.Status;
            var oldValues = new Dictionary<string, object?>();
            var newValues = new Dictionary<string, object?>();
            if (request.ReasonId.IsSpecified)
            {
                if (request.ReasonId.Value is null) throw new ApplicationValidationException("reason_id cannot be null.");
                var reason = await references.GetReasonAsync(request.ReasonId.Value.Value, ct).ConfigureAwait(false)
                    ?? throw new ApplicationNotFoundException("The requested visit reason does not exist.");
                if (!reason.IsActive) throw new ApplicationValidationException("The requested visit reason is inactive.");
                oldValues["reason_id"] = visit.ReasonId;
                visit.ReasonId = reason.Id; visit.Reason = reason; newValues["reason_id"] = reason.Id;
            }
            ApplyTextUpdate(request.Destination, "destination", 200, value => visit.Destination = value, oldValues, newValues, visit.Destination);
            ApplyTextUpdate(request.VisitedPerson, "visited_person", 200, value => visit.VisitedPerson = value, oldValues, newValues, visit.VisitedPerson);
            ApplyTextUpdate(request.Notes, "notes", 1000, value => visit.Notes = value, oldValues, newValues, visit.Notes);
            visit.UpdatedAt = Now();
            if (!await visits.SaveChangesAsync(visit, expectedStatus, transaction, ct).ConfigureAwait(false))
                throw new ApplicationConflictException("The visit changed while the operation was being processed.");
            await audit.RecordAsync(currentUser.UserId, "UPDATE_VISIT", "Visit", visit.Id, visit.BranchId,
                oldValues: oldValues, newValues: newValues, context: auditContext, transaction: transaction,
                cancellationToken: ct).ConfigureAwait(false);
            return visit;
        }, cancellationToken).ConfigureAwait(false);
        return VisitDtoMapper.ToDto(savedVisit);
    }

    public async Task<VisitDto> CompleteAsync(long visitId, VisitCompleteRequest request,
        AuditContext? auditContext, CancellationToken cancellationToken, long? assertedBranchId = null)
    {
        var context = await branchAccess.RequireCurrentContextAsync(currentUser.UserId, cancellationToken, assertedBranchId).ConfigureAwait(false);
        await permissions.RequirePermissionAsync(currentUser.UserId, "UPDATE_VISIT", context.BranchId, cancellationToken).ConfigureAwait(false);
        var savedVisit = await transactions.ExecuteWithTransactionAsync(async (transaction, ct) =>
        {
            var visit = await GetVisitForUpdate(visitId, context.BranchId, transaction, ct).ConfigureAwait(false);
            await permissions.RequirePermissionAsync(currentUser.UserId, "UPDATE_VISIT", visit.BranchId, ct).ConfigureAwait(false);
            if (visit.Status != VisitStatus.Active) throw new ApplicationConflictException("Only active visits can be completed.");
            var expectedStatus = visit.Status;
            var badge = visit.RegistrationDetails?.BadgeNumber;
            if (request.BadgeReturned && (!visit.BadgeReturnPending || badge is null))
                throw new ApplicationConflictException("The visit has no physical badge pending return.");
            var exitAt = request.ExitAt is null ? Now() : ApplicationTime.ToUtc(request.ExitAt.Value);
            visit.Complete(currentUser.UserId, exitAt);
            if (request.BadgeReturned) visit.BadgeReturnPending = false;
            visit.CompletedBy = await ResolveUser(currentUser.UserId, ct).ConfigureAwait(false);
            visit.UpdatedAt = Now();
            if (!await visits.SaveChangesAsync(visit, expectedStatus, transaction, ct).ConfigureAwait(false))
                throw new ApplicationConflictException("The visit changed while the operation was being processed.");
            await audit.RecordAsync(currentUser.UserId, "CHECKOUT_VISIT", "Visit", visit.Id, visit.BranchId,
                oldValues: new Dictionary<string, object?> { ["status"] = "ACTIVE" },
                newValues: new Dictionary<string, object?> { ["status"] = "COMPLETED", ["exit_at"] = exitAt },
                context: auditContext, transaction: transaction, cancellationToken: ct).ConfigureAwait(false);
            if (request.BadgeReturned)
                await RecordBadgeReturnAsync(visit, badge!, auditContext, transaction, ct).ConfigureAwait(false);
            return visit;
        }, cancellationToken).ConfigureAwait(false);
        return VisitDtoMapper.ToDto(savedVisit);
    }

    public async Task<VisitDto> CancelAsync(long visitId, VisitCancelRequest request,
        AuditContext? auditContext, CancellationToken cancellationToken, long? assertedBranchId = null)
    {
        var context = await branchAccess.RequireCurrentContextAsync(currentUser.UserId, cancellationToken, assertedBranchId).ConfigureAwait(false);
        await permissions.RequirePermissionAsync(currentUser.UserId, "UPDATE_VISIT", context.BranchId, cancellationToken).ConfigureAwait(false);
        InputValidators.StringLength(request.CancellationReason, "cancellation_reason", 1, 500);
        var savedVisit = await transactions.ExecuteWithTransactionAsync(async (transaction, ct) =>
        {
            var visit = await GetVisitForUpdate(visitId, context.BranchId, transaction, ct).ConfigureAwait(false);
            await permissions.RequirePermissionAsync(currentUser.UserId, "UPDATE_VISIT", visit.BranchId, ct).ConfigureAwait(false);
            if (visit.Status != VisitStatus.Active) throw new ApplicationConflictException("Only active visits can be cancelled.");
            var expectedStatus = visit.Status;
            var now = Now();
            visit.Cancel(currentUser.UserId, now, request.CancellationReason);
            visit.CancelledBy = await ResolveUser(currentUser.UserId, ct).ConfigureAwait(false);
            visit.UpdatedAt = now;
            if (!await visits.SaveChangesAsync(visit, expectedStatus, transaction, ct).ConfigureAwait(false))
                throw new ApplicationConflictException("The visit changed while the operation was being processed.");
            await audit.RecordAsync(currentUser.UserId, "CANCEL_VISIT", "Visit", visit.Id, visit.BranchId,
                oldValues: new Dictionary<string, object?> { ["status"] = "ACTIVE" },
                newValues: new Dictionary<string, object?>
                {
                    ["status"] = "CANCELLED", ["cancelled_at"] = now, ["cancellation_reason"] = visit.CancellationReason
                }, context: auditContext, transaction: transaction, cancellationToken: ct).ConfigureAwait(false);
            return visit;
        }, cancellationToken).ConfigureAwait(false);
        return VisitDtoMapper.ToDto(savedVisit);
    }

    public async Task<VisitDto> ConfirmBadgeReturnAsync(long visitId, AuditContext? auditContext,
        CancellationToken cancellationToken, long? assertedBranchId = null)
    {
        var context = await branchAccess.RequireCurrentContextAsync(currentUser.UserId, cancellationToken, assertedBranchId).ConfigureAwait(false);
        await permissions.RequirePermissionAsync(currentUser.UserId, "UPDATE_VISIT", context.BranchId, cancellationToken).ConfigureAwait(false);
        var savedVisit = await transactions.ExecuteWithTransactionAsync(async (transaction, ct) =>
        {
            var visit = await GetVisitForUpdate(visitId, context.BranchId, transaction, ct).ConfigureAwait(false);
            if (visit.Status == VisitStatus.Active || visit.RegistrationDetails?.BadgeNumber is not { } badge)
                throw new ApplicationConflictException("A physical badge can only be returned for a closed visit.");
            if (!visit.BadgeReturnPending) return visit;

            visit.BadgeReturnPending = false;
            visit.UpdatedAt = Now();
            if (!await visits.SaveChangesAsync(visit, visit.Status, transaction, ct).ConfigureAwait(false))
                throw new ApplicationConflictException("The visit changed while the operation was being processed.");
            await RecordBadgeReturnAsync(visit, badge, auditContext, transaction, ct).ConfigureAwait(false);
            return visit;
        }, cancellationToken).ConfigureAwait(false);
        return VisitDtoMapper.ToDto(savedVisit);
    }

    private Task RecordBadgeReturnAsync(Visit visit, string badge, AuditContext? auditContext,
        IApplicationTransaction transaction, CancellationToken cancellationToken) =>
        audit.RecordAsync(currentUser.UserId, "RETURN_VISIT_BADGE", "Visit", visit.Id, visit.BranchId,
            newValues: new Dictionary<string, object?> { ["badge_number"] = badge, ["badge_return_pending"] = false },
            context: auditContext, transaction: transaction, cancellationToken: cancellationToken);

    private async Task<Visit> GetVisit(long visitId, long branchId, CancellationToken cancellationToken) =>
        await visits.GetInBranchAsync(visitId, branchId, cancellationToken).ConfigureAwait(false)
        ?? throw new ApplicationNotFoundException("The requested visit does not exist.");

    private async Task<Visit> GetVisitForUpdate(long visitId, long branchId, IApplicationTransaction transaction,
        CancellationToken cancellationToken)
    {
        var visit = await visits.GetForUpdateInBranchAsync(visitId, branchId, transaction, cancellationToken).ConfigureAwait(false)
            ?? throw new ApplicationNotFoundException("The requested visit does not exist.");
        if (visit.BranchId != branchId)
            throw new ApplicationNotFoundException("The requested visit does not exist.");
        return visit;
    }

    private async Task<Branch> ResolveBranch(long branchId, CancellationToken cancellationToken) =>
        (await references.GetBranchAsync(branchId, cancellationToken).ConfigureAwait(false))
        ?? throw new ApplicationNotFoundException("The authorized branch does not exist.");

    private async Task<User> ResolveUser(long userId, CancellationToken cancellationToken) =>
        (await references.GetUserAsync(userId, cancellationToken).ConfigureAwait(false))
        ?? throw new ApplicationNotFoundException("The authenticated user does not exist.");

    private DateTime Now() => ApplicationTime.ToUtc(clock.UtcNow);

    private static void ValidateCreate(VisitCreateRequest request)
    {
        InputValidators.MaxLength(request.Destination, 200, "destination");
        InputValidators.MaxLength(request.VisitedPerson, 200, "visited_person");
        InputValidators.MaxLength(request.Notes, 1000, "notes");
    }

    private static void ValidateDateRange(DateTime? from, DateTime? to)
    {
        if (from is not null && to is not null && from >= to)
            throw new ApplicationValidationException("date_to must be later than date_from; the upper bound is exclusive.");
    }

    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void ApplyTextUpdate(FieldUpdate<string?> field, string name, int maximumLength,
        Action<string?> assign, IDictionary<string, object?> oldValues, IDictionary<string, object?> newValues, string? oldValue)
    {
        if (!field.IsSpecified) return;
        InputValidators.MaxLength(field.Value, maximumLength, name);
        oldValues[name] = oldValue;
        var normalized = NormalizeOptional(field.Value);
        assign(normalized);
        newValues[name] = normalized;
    }
}
