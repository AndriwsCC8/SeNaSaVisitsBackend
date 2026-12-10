ALTER TABLE dbo.visits ADD badge_return_pending bit NOT NULL
    CONSTRAINT df_visits_badge_return_pending DEFAULT (0);
GO

;WITH assignments AS (
    SELECT id, status, exit_at, completed_by_user_id,
        ROW_NUMBER() OVER (PARTITION BY branch_id, JSON_VALUE(registration_details, '$.BadgeNumber') ORDER BY id DESC) AS latest
    FROM dbo.visits
    WHERE NULLIF(JSON_VALUE(registration_details, '$.BadgeNumber'), '') IS NOT NULL
)
UPDATE v SET badge_return_pending = 1
FROM dbo.visits v
JOIN assignments a ON a.id = v.id
WHERE a.status = 'ACTIVE'
   OR (a.latest = 1 AND a.status = 'COMPLETED' AND a.exit_at IS NOT NULL AND a.completed_by_user_id IS NULL);
