using System.Data;
using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.Infrastructure.Persistence;

public sealed class SqlNotificationFeed(ISqlConnectionFactory factory, ISqlTransactionAccessor accessor) : INotificationFeed
{
    public Task<IReadOnlyList<NotificationEvent>> ReadAsync(long? branchId, bool visits, bool administrator, bool globalUserChanges,
        DateTime nowUtc, CancellationToken cancellationToken) =>
        SqlExecution.WithConnectionAsync<IReadOnlyList<NotificationEvent>>(factory, accessor, null, async (connection, transaction) =>
        {
            const string sql = """
                WITH branch_visits AS (
                    SELECT v.id, v.branch_id, v.status, v.entry_at, v.exit_at, v.cancelled_at,
                        v.registered_by_user_id, v.completed_by_user_id, v.cancelled_by_user_id,
                        CONCAT(p.first_name, N' ', p.last_name) AS subject,
                        TRY_CONVERT(int, JSON_VALUE(v.registration_details,'$.EstimatedMinutes')) AS minutes,
                        TRY_CONVERT(date, JSON_VALUE(v.registration_details,'$.ExpectedEndDate')) AS end_date
                    FROM dbo.visits v JOIN dbo.visitors p ON p.id=v.visitor_id
                    WHERE @visits=1 AND v.branch_id=@branch
                        AND (v.status='ACTIVE' OR v.entry_at>=@since OR v.exit_at>=@since OR v.cancelled_at>=@since)
                ), events AS (
                    SELECT v.id AS source_id, v.id AS visit_id, v.subject, event.kind, event.at, event.actor_id, v.branch_id
                    FROM branch_visits v
                    CROSS APPLY (VALUES
                        (N'ENTRY',v.entry_at,v.registered_by_user_id),
                        (N'EXIT',v.exit_at,v.completed_by_user_id),
                        (N'CANCELLED',v.cancelled_at,v.cancelled_by_user_id),
                        (N'OVERDUE', CASE WHEN v.status='ACTIVE' THEN CASE
                            WHEN v.end_date<'9999-12-31' THEN DATEADD(hour,28,CONVERT(datetime2,v.end_date))
                            WHEN v.minutes BETWEEN 1 AND 1440 AND v.entry_at<'9999-12-30' THEN DATEADD(minute,v.minutes,v.entry_at)
                        END END,NULL)
                    ) event(kind,at,actor_id)
                    WHERE event.at<=@now AND (event.kind=N'OVERDUE' OR (@administrator=1 AND event.at>=@since))
                    UNION ALL
                    SELECT a.id,NULL,u.username,event.kind,a.created_at,a.actor_user_id,a.branch_id
                    FROM dbo.audit_logs a
                    CROSS APPLY (VALUES (CASE WHEN ISJSON(a.new_values)=1 THEN a.new_values END)) data(values_json)
                    CROSS APPLY (VALUES (CASE
                        WHEN a.action=N'UPDATE_USER' AND NULLIF(JSON_VALUE(data.values_json,'$.role_code'),N'') IS NOT NULL
                            THEN N'CHANGE_USER_ROLE'
                        WHEN a.action IN (N'CREATE_USER',N'ASSIGN_USER_BRANCH',N'MOVE_USER_BRANCH',
                            N'UPDATE_BRANCH_CONFIGURATION',N'BLOCKED_VISITOR_ENTRY') THEN a.action
                    END)) event(kind)
                    LEFT JOIN dbo.users u ON u.id=CASE
                        WHEN a.entity_type=N'User' THEN a.entity_id
                        WHEN a.action=N'ASSIGN_USER_BRANCH' THEN TRY_CONVERT(bigint,JSON_VALUE(data.values_json,'$.user_id'))
                    END
                    WHERE a.created_at BETWEEN @since AND @now AND event.kind IS NOT NULL
                )
                SELECT TOP (100) CONCAT(e.kind,N':',e.source_id) AS event_key,e.kind,e.at,e.visit_id,e.subject,
                    CASE WHEN actor.id IS NOT NULL THEN CONCAT(actor.first_name,N' ',actor.last_name) END AS actor_name,
                    scope.branch_id, activity_branch.name AS branch_name,
                    CASE WHEN @global_user_changes=1 THEN actor_branch.name END AS actor_branch_name
                FROM events e
                LEFT JOIN dbo.users actor ON actor.id=e.actor_id
                OUTER APPLY (
                    SELECT TOP (1) a.branch_id
                    FROM dbo.user_branch_assignments a
                    WHERE a.user_id=e.actor_id AND a.status IN ('ACTIVE','ENDED')
                        AND a.valid_from<=e.at AND (a.valid_until IS NULL OR a.valid_until>e.at)
                    ORDER BY a.valid_from DESC,a.id DESC
                ) assignment
                CROSS APPLY (VALUES (COALESCE(e.branch_id,assignment.branch_id))) scope(branch_id)
                LEFT JOIN dbo.branches activity_branch ON activity_branch.id=scope.branch_id
                LEFT JOIN dbo.branches actor_branch ON actor_branch.id=assignment.branch_id
                WHERE (@global_user_changes=1 AND e.kind IN
                    (N'CREATE_USER',N'CHANGE_USER_ROLE',N'ASSIGN_USER_BRANCH',N'MOVE_USER_BRANCH'))
                    OR (scope.branch_id=@branch AND
                        (e.visit_id IS NOT NULL OR e.kind=N'CREATE_USER' OR (@administrator=1 AND
                            (e.kind IN (N'CHANGE_USER_ROLE',N'ASSIGN_USER_BRANCH',N'MOVE_USER_BRANCH',N'UPDATE_BRANCH_CONFIGURATION')
                             OR (@visits=1 AND e.kind=N'BLOCKED_VISITOR_ENTRY')))))
                ORDER BY e.at DESC,event_key DESC;
                """;
            await using var command = SqlExecution.Command(connection, transaction, sql,
                SqlExecution.Parameter("@branch", SqlDbType.BigInt, branchId),
                SqlExecution.Parameter("@visits", SqlDbType.Bit, visits),
                SqlExecution.Parameter("@administrator", SqlDbType.Bit, administrator),
                SqlExecution.Parameter("@global_user_changes", SqlDbType.Bit, globalUserChanges),
                SqlExecution.Parameter("@now", SqlDbType.DateTime2, nowUtc),
                SqlExecution.Parameter("@since", SqlDbType.DateTime2, nowUtc.AddDays(-30)));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var items = new List<NotificationEvent>();
            while (await reader.ReadAsync(cancellationToken))
                items.Add(new(reader.GetString(0), reader.GetString(1), SqlExecution.UtcDateTime(reader, "at"),
                    SqlExecution.NullableInt64(reader, "visit_id"), SqlExecution.NullableString(reader, "subject"),
                    SqlExecution.NullableString(reader, "actor_name"), SqlExecution.NullableInt64(reader, "branch_id"),
                    SqlExecution.NullableString(reader, "branch_name"), SqlExecution.NullableString(reader, "actor_branch_name")));
            return items;
        }, cancellationToken);
}
