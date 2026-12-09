ALTER TABLE dbo.visitors ADD created_branch_id bigint NULL
    CONSTRAINT fk_visitors_created_branch REFERENCES dbo.branches(id);
GO
CREATE INDEX ix_visitors_created_branch ON dbo.visitors(created_branch_id);
GO
UPDATE v SET created_branch_id = COALESCE(event.branch_id, assignment.branch_id)
FROM dbo.visitors v
CROSS APPLY (
    SELECT TOP (1) a.actor_user_id, a.branch_id, a.created_at
    FROM dbo.audit_logs a
    WHERE a.entity_type=N'Visitor' AND a.entity_id=v.id AND a.action=N'CREATE_VISITOR'
    ORDER BY a.created_at, a.id
) event
OUTER APPLY (
    SELECT MIN(a.branch_id) AS branch_id
    FROM dbo.user_branch_assignments a
    WHERE a.user_id=event.actor_user_id AND a.status IN ('ACTIVE','ENDED')
        AND a.valid_from<=event.created_at AND (a.valid_until IS NULL OR a.valid_until>event.created_at)
    HAVING COUNT(DISTINCT a.branch_id)=1
) assignment
WHERE COALESCE(event.branch_id, assignment.branch_id) IS NOT NULL;
