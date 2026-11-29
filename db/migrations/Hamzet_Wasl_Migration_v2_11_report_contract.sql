-- v2.11: report contract. Idempotent; the API also applies this at startup (SchemaUpgrades).
-- 1) a safety report may name a user without a help request
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.SAFETY_REPORT') AND name = N'request_id' AND is_nullable = 0)
    ALTER TABLE dbo.SAFETY_REPORT ALTER COLUMN request_id UNIQUEIDENTIFIER NULL;
GO
-- 2) one live offer per (request, volunteer); skipped when duplicate offers already exist (clean them first)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HELP_OFFER_request_volunteer' AND object_id = OBJECT_ID(N'dbo.HELP_OFFER'))
   AND NOT EXISTS (SELECT 1 FROM dbo.HELP_OFFER WHERE status <> N'withdrawn' GROUP BY request_id, volunteer_id HAVING COUNT(*) > 1)
    CREATE UNIQUE INDEX UX_HELP_OFFER_request_volunteer ON dbo.HELP_OFFER(request_id, volunteer_id) WHERE status <> N'withdrawn';
GO
-- 3) append-only audit log
IF OBJECT_ID(N'dbo.TR_ADMIN_AUDIT_immutable', N'TR') IS NULL
    EXEC(N'CREATE TRIGGER dbo.TR_ADMIN_AUDIT_immutable ON dbo.ADMIN_AUDIT AFTER UPDATE, DELETE AS BEGIN THROW 51000, N''ADMIN_AUDIT is append-only.'', 1; END');
GO
-- 4) quick phrases (tools/phrases)
IF OBJECT_ID(N'dbo.QUICK_PHRASE', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.QUICK_PHRASE (
        phrase_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_QUICK_PHRASE_phrase_id DEFAULT NEWSEQUENTIALID(),
        owner_user_id UNIQUEIDENTIFIER NOT NULL,
        phrase_text NVARCHAR(300) NOT NULL,
        created_at DATETIME2(0) NOT NULL CONSTRAINT DF_QUICK_PHRASE_created_at DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_QUICK_PHRASE PRIMARY KEY (phrase_id),
        CONSTRAINT FK_QUICK_PHRASE_owner_user_id FOREIGN KEY (owner_user_id) REFERENCES dbo.USER_ACCOUNT(user_id)
    );
    CREATE INDEX IX_QUICK_PHRASE_owner_user_id ON dbo.QUICK_PHRASE(owner_user_id);
END;
GO
