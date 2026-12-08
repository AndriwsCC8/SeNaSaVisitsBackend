ALTER TABLE dbo.branches ADD
    automatic_checkout bit NOT NULL CONSTRAINT df_branches_automatic_checkout DEFAULT (0),
    checkout_time time(0) NOT NULL CONSTRAINT df_branches_checkout_time DEFAULT ('18:00:00'),
    audit_enabled bit NOT NULL CONSTRAINT df_branches_audit_enabled DEFAULT (1),
    idle_session_minutes int NOT NULL CONSTRAINT df_branches_idle_session_minutes DEFAULT (30),
    CONSTRAINT ck_branches_idle_session_minutes CHECK (idle_session_minutes IN (5, 10, 15, 30, 60));
