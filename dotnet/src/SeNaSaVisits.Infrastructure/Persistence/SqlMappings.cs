using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;

namespace SeNaSaVisits.Infrastructure.Persistence;

internal static class SqlMappings
{
    public static PermissionScope PermissionScope(string value) => value switch
    {
        "BRANCH" => Domain.Enums.PermissionScope.Branch,
        "GLOBAL" => Domain.Enums.PermissionScope.Global,
        _ => throw new InvalidOperationException($"Unsupported permission scope '{value}'.")
    };

    public static PermissionEffect PermissionEffect(string value) => value switch
    {
        "ALLOW" => Domain.Enums.PermissionEffect.Allow,
        "DENY" => Domain.Enums.PermissionEffect.Deny,
        _ => throw new InvalidOperationException($"Unsupported permission effect '{value}'.")
    };

    public static UserBranchAssignmentStatus AssignmentStatus(string value) => value switch
    {
        "ACTIVE" => UserBranchAssignmentStatus.Active,
        "ENDED" => UserBranchAssignmentStatus.Ended,
        "CANCELLED" => UserBranchAssignmentStatus.Cancelled,
        _ => throw new InvalidOperationException($"Unsupported assignment status '{value}'.")
    };

    public static UserBranchAssignment MapAssignment(System.Data.Common.DbDataReader reader)
    {
        var branch = new Branch
        {
            Id = reader.GetInt64(reader.GetOrdinal("branch_id")),
            Code = reader.GetString(reader.GetOrdinal("branch_code")),
            Name = reader.GetString(reader.GetOrdinal("branch_name")),
            BranchTypeId = reader.GetInt64(reader.GetOrdinal("branch_type_id")),
            IsActive = reader.GetBoolean(reader.GetOrdinal("branch_is_active"))
        };
        return new UserBranchAssignment
        {
            Id = reader.GetInt64(reader.GetOrdinal("assignment_id")),
            UserId = reader.GetInt64(reader.GetOrdinal("user_id")),
            BranchId = branch.Id,
            Branch = branch,
            ValidFrom = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("valid_from")), DateTimeKind.Utc),
            ValidUntil = reader.IsDBNull(reader.GetOrdinal("valid_until")) ? null : DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("valid_until")), DateTimeKind.Utc),
            AssignedByUserId = reader.GetInt64(reader.GetOrdinal("assigned_by_user_id")),
            Reason = reader.IsDBNull(reader.GetOrdinal("reason")) ? null : reader.GetString(reader.GetOrdinal("reason")),
            Status = AssignmentStatus(reader.GetString(reader.GetOrdinal("status"))),
            CreatedAt = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("created_at")), DateTimeKind.Utc),
            UpdatedAt = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("updated_at")), DateTimeKind.Utc)
        };
    }
}
