-- Use the existing Dashboard grant's assigning user when upgrading a provisioned database.
-- On a fresh database, the authorization catalog creates the grant during provisioning.
INSERT dbo.role_permissions (role_id, permission_id, assigned_by_user_id)
SELECT r.id, p.id, provisioned.assigned_by_user_id
FROM dbo.roles r
CROSS JOIN dbo.permissions p
CROSS APPLY (
    SELECT TOP (1) rp.assigned_by_user_id
    FROM dbo.role_permissions rp
    WHERE rp.permission_id = p.id AND rp.is_active = 1
    ORDER BY rp.id
) provisioned
WHERE r.code = 'RECEPTIONIST' AND p.code = 'VIEW_DASHBOARD'
  AND NOT EXISTS (
      SELECT 1 FROM dbo.role_permissions rp
      WHERE rp.role_id = r.id AND rp.permission_id = p.id AND rp.is_active = 1
  );
