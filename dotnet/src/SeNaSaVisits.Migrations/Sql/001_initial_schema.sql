CREATE TABLE dbo.branch_types (
    id BIGINT NOT NULL IDENTITY,
    code NVARCHAR(30) NOT NULL,
    name NVARCHAR(100) NOT NULL,
    description NVARCHAR(500) NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    UNIQUE (code)
);

GO

CREATE TABLE dbo.permissions (
    id BIGINT NOT NULL IDENTITY,
    code NVARCHAR(80) NOT NULL,
    name NVARCHAR(120) NOT NULL,
    description NVARCHAR(500) NULL,
    resource NVARCHAR(80) NOT NULL,
    action NVARCHAR(80) NOT NULL,
    scope NVARCHAR(20) NOT NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    CONSTRAINT ck_permissions_scope CHECK (scope IN ('BRANCH', 'GLOBAL'))
);

GO

CREATE UNIQUE INDEX ix_permissions_code ON dbo.permissions (code);

GO

CREATE TABLE dbo.roles (
    id BIGINT NOT NULL IDENTITY,
    code NVARCHAR(50) NOT NULL,
    name NVARCHAR(100) NOT NULL,
    description NVARCHAR(500) NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id)
);

GO

CREATE UNIQUE INDEX ix_roles_code ON dbo.roles (code);

GO

CREATE TABLE dbo.users (
    id BIGINT NOT NULL IDENTITY,
    username NVARCHAR(80) NOT NULL,
    email NVARCHAR(254) NULL,
    first_name NVARCHAR(100) NOT NULL,
    last_name NVARCHAR(100) NOT NULL,
    employee_code NVARCHAR(50) NULL,
    password_hash NVARCHAR(255) NOT NULL,
    is_active BIT NOT NULL DEFAULT '1',
    deactivated_at DATETIME2(3) NULL,
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id)
);

GO

CREATE UNIQUE INDEX ix_users_email ON dbo.users (email) WHERE email IS NOT NULL;

GO

CREATE UNIQUE INDEX ix_users_employee_code ON dbo.users (employee_code) WHERE employee_code IS NOT NULL;

GO

CREATE UNIQUE INDEX ix_users_username ON dbo.users (username);

GO

CREATE TABLE dbo.visit_reasons (
    id BIGINT NOT NULL IDENTITY,
    code NVARCHAR(50) NOT NULL,
    name NVARCHAR(120) NOT NULL,
    description NVARCHAR(500) NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id)
);

GO

CREATE UNIQUE INDEX ix_visit_reasons_code ON dbo.visit_reasons (code);

GO

CREATE TABLE dbo.visitor_types (
    id BIGINT NOT NULL IDENTITY,
    code NVARCHAR(50) NOT NULL,
    name NVARCHAR(100) NOT NULL,
    description NVARCHAR(500) NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id)
);

GO

CREATE UNIQUE INDEX ix_visitor_types_code ON dbo.visitor_types (code);

GO

CREATE TABLE dbo.branches (
    id BIGINT NOT NULL IDENTITY,
    code NVARCHAR(30) NOT NULL,
    name NVARCHAR(200) NOT NULL,
    branch_type_id BIGINT NOT NULL,
    region NVARCHAR(100) NULL,
    address NVARCHAR(300) NULL,
    phone NVARCHAR(30) NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    FOREIGN KEY(branch_type_id) REFERENCES dbo.branch_types (id) ON DELETE NO ACTION,
    UNIQUE (code)
);

GO

CREATE INDEX ix_branches_branch_type_id ON dbo.branches (branch_type_id);

GO

CREATE TABLE dbo.role_permissions (
    id BIGINT NOT NULL IDENTITY,
    role_id BIGINT NOT NULL,
    permission_id BIGINT NOT NULL,
    assigned_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    assigned_by_user_id BIGINT NOT NULL,
    is_active BIT NOT NULL DEFAULT '1',
    PRIMARY KEY (id),
    FOREIGN KEY(assigned_by_user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION,
    FOREIGN KEY(permission_id) REFERENCES dbo.permissions (id) ON DELETE NO ACTION,
    FOREIGN KEY(role_id) REFERENCES dbo.roles (id) ON DELETE NO ACTION
);

GO

CREATE UNIQUE INDEX ux_role_permissions_active ON dbo.role_permissions (role_id, permission_id) WHERE is_active = 1;

GO

CREATE TABLE dbo.user_roles (
    id BIGINT NOT NULL IDENTITY,
    user_id BIGINT NOT NULL,
    role_id BIGINT NOT NULL,
    assigned_by_user_id BIGINT NOT NULL,
    assigned_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    revoked_at DATETIME2(3) NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    FOREIGN KEY(assigned_by_user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION,
    FOREIGN KEY(role_id) REFERENCES dbo.roles (id) ON DELETE NO ACTION,
    FOREIGN KEY(user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION
);

GO

CREATE UNIQUE INDEX ux_user_roles_active ON dbo.user_roles (user_id, role_id) WHERE is_active = 1;

GO

CREATE TABLE dbo.visitors (
    id BIGINT NOT NULL IDENTITY,
    identification NVARCHAR(50) NULL,
    identification_normalized NVARCHAR(50) NULL,
    first_name NVARCHAR(100) NOT NULL,
    last_name NVARCHAR(100) NOT NULL,
    phone NVARCHAR(30) NULL,
    email NVARCHAR(254) NULL,
    company NVARCHAR(200) NULL,
    visitor_type_id BIGINT NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    FOREIGN KEY(visitor_type_id) REFERENCES dbo.visitor_types (id) ON DELETE NO ACTION
);

GO

CREATE UNIQUE INDEX ux_visitors_identification_normalized ON dbo.visitors (identification_normalized) WHERE identification_normalized IS NOT NULL;

GO

CREATE TABLE dbo.audit_logs (
    id BIGINT NOT NULL IDENTITY,
    actor_user_id BIGINT NULL,
    action NVARCHAR(60) NOT NULL,
    entity_type NVARCHAR(80) NOT NULL,
    entity_id BIGINT NULL,
    branch_id BIGINT NULL,
    old_values NVARCHAR(max) NULL,
    new_values NVARCHAR(max) NULL,
    ip_address VARCHAR(45) NULL,
    user_agent NVARCHAR(500) NULL,
    correlation_id NVARCHAR(100) NULL,
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    FOREIGN KEY(actor_user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION,
    FOREIGN KEY(branch_id) REFERENCES dbo.branches (id) ON DELETE NO ACTION
);

GO

CREATE INDEX ix_audit_logs_actor_created_at ON dbo.audit_logs (actor_user_id, created_at);

GO

CREATE INDEX ix_audit_logs_branch_created_at ON dbo.audit_logs (branch_id, created_at);

GO

CREATE INDEX ix_audit_logs_created_at ON dbo.audit_logs (created_at);

GO

CREATE INDEX ix_audit_logs_entity_created_at ON dbo.audit_logs (entity_type, entity_id, created_at);

GO

CREATE TABLE dbo.notifications (
    id BIGINT NOT NULL IDENTITY,
    user_id BIGINT NOT NULL,
    branch_id BIGINT NULL,
    title NVARCHAR(200) NOT NULL,
    message NVARCHAR(1000) NOT NULL,
    type NVARCHAR(50) NOT NULL,
    is_read BIT NOT NULL DEFAULT '0',
    read_at DATETIME2(3) NULL,
    related_entity_type NVARCHAR(80) NULL,
    related_entity_id BIGINT NULL,
    created_at DATETIME2(3) NOT NULL DEFAULT 'SYSUTCDATETIME()',
    PRIMARY KEY (id),
    CONSTRAINT ck_notifications_read_state CHECK ((is_read = 1 AND read_at IS NOT NULL) OR (is_read = 0 AND read_at IS NULL)),
    FOREIGN KEY(branch_id) REFERENCES dbo.branches (id) ON DELETE NO ACTION,
    FOREIGN KEY(user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION
);

GO

CREATE INDEX ix_notifications_user_read_created ON dbo.notifications (user_id, is_read, created_at);

GO

CREATE TABLE dbo.user_branch_assignments (
    id BIGINT NOT NULL IDENTITY,
    user_id BIGINT NOT NULL,
    branch_id BIGINT NOT NULL,
    valid_from DATETIME2(3) NOT NULL,
    valid_until DATETIME2(3) NULL,
    assigned_by_user_id BIGINT NOT NULL,
    reason NVARCHAR(500) NULL,
    status NVARCHAR(30) NOT NULL,
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    CONSTRAINT ck_assignments_status_dates CHECK ((status = 'ACTIVE' AND valid_until IS NULL) OR (status IN ('ENDED', 'CANCELLED') AND valid_until IS NOT NULL)),
    CONSTRAINT ck_assignments_status CHECK (status IN ('ACTIVE', 'ENDED', 'CANCELLED')),
    CONSTRAINT ck_assignments_valid_dates CHECK (valid_until IS NULL OR valid_until > valid_from),
    FOREIGN KEY(assigned_by_user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION,
    FOREIGN KEY(branch_id) REFERENCES dbo.branches (id) ON DELETE NO ACTION,
    FOREIGN KEY(user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION
);

GO

CREATE INDEX ix_assignments_branch_dates ON dbo.user_branch_assignments (branch_id, valid_from, valid_until);

GO

CREATE INDEX ix_assignments_user_dates ON dbo.user_branch_assignments (user_id, valid_from, valid_until);

GO

CREATE UNIQUE INDEX ux_assignments_active_user ON dbo.user_branch_assignments (user_id) WHERE valid_until IS NULL AND status = 'ACTIVE';

GO

CREATE TABLE dbo.user_permissions (
    id BIGINT NOT NULL IDENTITY,
    user_id BIGINT NOT NULL,
    permission_id BIGINT NOT NULL,
    branch_id BIGINT NULL,
    effect NVARCHAR(10) NOT NULL,
    valid_from DATETIME2(3) NOT NULL,
    valid_until DATETIME2(3) NULL,
    assigned_by_user_id BIGINT NOT NULL,
    is_active BIT NOT NULL DEFAULT '1',
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    CONSTRAINT ck_user_permissions_effect CHECK (effect IN ('ALLOW', 'DENY')),
    CONSTRAINT ck_user_permissions_valid_dates CHECK (valid_until IS NULL OR valid_until > valid_from),
    FOREIGN KEY(assigned_by_user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION,
    FOREIGN KEY(branch_id) REFERENCES dbo.branches (id) ON DELETE NO ACTION,
    FOREIGN KEY(permission_id) REFERENCES dbo.permissions (id) ON DELETE NO ACTION,
    FOREIGN KEY(user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION
);

GO

CREATE INDEX ix_user_permissions_lookup ON dbo.user_permissions (user_id, branch_id, permission_id, valid_from, valid_until);

GO

CREATE TABLE dbo.visits (
    id BIGINT NOT NULL IDENTITY,
    visitor_id BIGINT NOT NULL,
    branch_id BIGINT NOT NULL,
    registered_by_user_id BIGINT NOT NULL,
    entry_at DATETIME2(3) NOT NULL,
    exit_at DATETIME2(3) NULL,
    reason_id BIGINT NOT NULL,
    destination NVARCHAR(200) NULL,
    visited_person NVARCHAR(200) NULL,
    status NVARCHAR(30) NOT NULL,
    notes NVARCHAR(1000) NULL,
    completed_by_user_id BIGINT NULL,
    cancelled_by_user_id BIGINT NULL,
    cancelled_at DATETIME2(3) NULL,
    cancellation_reason NVARCHAR(500) NULL,
    created_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (id),
    CONSTRAINT ck_visits_cancellation_data CHECK ((status = 'CANCELLED' AND cancelled_by_user_id IS NOT NULL AND cancelled_at IS NOT NULL AND cancellation_reason IS NOT NULL) OR status <> 'CANCELLED'),
    CONSTRAINT ck_visits_status CHECK (status IN ('ACTIVE', 'COMPLETED', 'CANCELLED')),
    CONSTRAINT ck_visits_exit_after_entry CHECK (exit_at IS NULL OR exit_at >= entry_at),
    FOREIGN KEY(branch_id) REFERENCES dbo.branches (id) ON DELETE NO ACTION,
    FOREIGN KEY(cancelled_by_user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION,
    FOREIGN KEY(completed_by_user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION,
    FOREIGN KEY(reason_id) REFERENCES dbo.visit_reasons (id) ON DELETE NO ACTION,
    FOREIGN KEY(registered_by_user_id) REFERENCES dbo.users (id) ON DELETE NO ACTION,
    FOREIGN KEY(visitor_id) REFERENCES dbo.visitors (id) ON DELETE NO ACTION
);

GO

CREATE INDEX ix_visits_branch_entry ON dbo.visits (branch_id, entry_at);

GO

CREATE INDEX ix_visits_branch_status_entry ON dbo.visits (branch_id, status, entry_at);

GO

CREATE INDEX ix_visits_visitor_entry ON dbo.visits (visitor_id, entry_at);

GO
