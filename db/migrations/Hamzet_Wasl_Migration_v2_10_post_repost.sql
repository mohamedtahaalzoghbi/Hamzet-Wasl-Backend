-- v2.10: reposts of social posts (one per account, optional comment). One new table, nothing else changes.
-- Idempotent; the API also applies this at startup (SchemaUpgrades).
IF OBJECT_ID(N'dbo.POST_REPOST', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.POST_REPOST (
        post_id UNIQUEIDENTIFIER NOT NULL,
        user_id UNIQUEIDENTIFIER NOT NULL,
        comment NVARCHAR(1000) NULL,
        created_at DATETIME2(0) NOT NULL CONSTRAINT DF_POST_REPOST_created_at DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_POST_REPOST PRIMARY KEY (post_id, user_id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_POST_REPOST_post_id')
    ALTER TABLE dbo.POST_REPOST ADD CONSTRAINT FK_POST_REPOST_post_id FOREIGN KEY (post_id) REFERENCES dbo.POST(post_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_POST_REPOST_user_id')
    ALTER TABLE dbo.POST_REPOST ADD CONSTRAINT FK_POST_REPOST_user_id FOREIGN KEY (user_id) REFERENCES dbo.USER_ACCOUNT(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_POST_REPOST_user_id' AND object_id = OBJECT_ID(N'dbo.POST_REPOST'))
    CREATE INDEX IX_POST_REPOST_user_id ON dbo.POST_REPOST(user_id);
