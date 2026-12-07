-- Use sqlcmd -b -d <authorized empty test database> -v TestDatabase=<same database>.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME() <> N'$(TestDatabase)' OR DB_NAME() IN (N'master', N'tempdb', N'model', N'msdb')
    THROW 50000, 'The connection is not on the selected test database.', 1;

BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM dbo.branch_types)
    OR EXISTS (SELECT 1 FROM dbo.branches)
    OR EXISTS (SELECT 1 FROM dbo.users)
    OR EXISTS (SELECT 1 FROM dbo.visitors)
    OR EXISTS (SELECT 1 FROM dbo.visit_reasons)
    OR EXISTS (SELECT 1 FROM dbo.permissions)
    THROW 50001, 'Apply this fixture only to an empty application database.', 1;

INSERT dbo.branch_types (code, name) VALUES (N'4C', N'Tipo ficticio 4C');
DECLARE @branchType bigint = SCOPE_IDENTITY();
INSERT dbo.branches (code, name, branch_type_id) VALUES (N'4C-A', N'Sucursal ficticia A', @branchType);
DECLARE @branch bigint = SCOPE_IDENTITY();
INSERT dbo.branches (code, name, branch_type_id) VALUES (N'4C-B', N'Sucursal ficticia B', @branchType);
DECLARE @otherBranch bigint = SCOPE_IDENTITY();

INSERT dbo.users (username, first_name, last_name, password_hash)
VALUES (N'fixture-4c-actor', N'Actor', N'Ficticio', N'fixture-no-password-login');
DECLARE @actor bigint = SCOPE_IDENTITY();
INSERT dbo.users (username, first_name, last_name, password_hash)
VALUES (N'fixture-4c-unassigned', N'Usuario', N'Sin asignación', N'fixture-no-password-login');
DECLARE @unassigned bigint = SCOPE_IDENTITY();
INSERT dbo.visitors (first_name, last_name, identification, identification_normalized)
VALUES (N'Visitante', N'Ficticio', N'001-0000000-1', N'00100000001');
DECLARE @visitor bigint = SCOPE_IDENTITY();
INSERT dbo.visit_reasons (code, name) VALUES (N'4C-TEST', N'Motivo ficticio');
DECLARE @reason bigint = SCOPE_IDENTITY();

INSERT dbo.user_branch_assignments (user_id, branch_id, valid_from, assigned_by_user_id, status)
VALUES (@actor, @branch, '2026-12-01T00:00:00', @actor, N'ACTIVE');
INSERT dbo.permissions (code, name, resource, action, scope)
VALUES (N'VIEW_VISITS', N'View visits', N'visits', N'view', N'BRANCH'),
       (N'CREATE_VISIT', N'Create visit', N'visits', N'create', N'BRANCH'),
       (N'UPDATE_VISIT', N'Update visit', N'visits', N'update', N'BRANCH'),
       (N'VIEW_REPORTS', N'View reports', N'reports', N'view', N'BRANCH'),
       (N'VIEW_AUDIT_LOGS', N'View audit', N'audit', N'view', N'GLOBAL'),
       (N'MOVE_USER_BRANCH', N'Move user', N'users', N'move', N'GLOBAL');
INSERT dbo.user_permissions (user_id, permission_id, branch_id, effect, valid_from, assigned_by_user_id)
SELECT @actor, id, CASE WHEN scope = N'BRANCH' THEN @branch END, N'ALLOW', '2026-12-01T00:00:00', @actor
FROM dbo.permissions;

INSERT dbo.visits (visitor_id, branch_id, registered_by_user_id, entry_at, reason_id, status, notes)
VALUES (@visitor, @branch, @actor, '2026-12-03T12:00:00', @reason, N'ACTIVE', N'4C original');
DECLARE @visit bigint = SCOPE_IDENTITY();
INSERT dbo.visits (visitor_id, branch_id, registered_by_user_id, entry_at, reason_id, status)
VALUES (@visitor, @otherBranch, @actor, '2026-12-03T12:00:00', @reason, N'ACTIVE');
DECLARE @otherVisit bigint = SCOPE_IDENTITY();

COMMIT TRANSACTION;
SELECT @branch AS branch_id, @otherBranch AS other_branch_id, @actor AS actor_id,
       @unassigned AS unassigned_user_id, @visitor AS visitor_id, @reason AS reason_id,
       @visit AS visit_id, @otherVisit AS other_visit_id;
