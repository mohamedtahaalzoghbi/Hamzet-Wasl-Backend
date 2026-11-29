using Microsoft.EntityFrameworkCore;

namespace HamzetWasl.Infrastructure.Persistence;

/// <summary>Idempotent upgrades for databases created from an older schema script. Safe to run on every start.</summary>
public static class SchemaUpgrades
{
    public static async Task ApplyAsync(HamzetWaslDbContext db, CancellationToken ct = default)
    {
        // v2.5: shop role, shop organization type, SHOP_PRODUCT. Only rewrites constraints that do not yet allow 'shop'.
        const string sql = """
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ACCOUNT_ROLE_role_name' AND definition NOT LIKE N'%shop%')
BEGIN
    ALTER TABLE dbo.ACCOUNT_ROLE DROP CONSTRAINT CK_ACCOUNT_ROLE_role_name;
    ALTER TABLE dbo.ACCOUNT_ROLE ADD CONSTRAINT CK_ACCOUNT_ROLE_role_name CHECK (role_name IN (N'disabled_user', N'volunteer', N'association', N'company', N'shop', N'admin'));
END;
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ORGANIZATION_organization_type' AND definition NOT LIKE N'%shop%')
BEGIN
    ALTER TABLE dbo.ORGANIZATION DROP CONSTRAINT CK_ORGANIZATION_organization_type;
    ALTER TABLE dbo.ORGANIZATION ADD CONSTRAINT CK_ORGANIZATION_organization_type CHECK (organization_type IN (N'association', N'company', N'shop'));
END;
IF OBJECT_ID(N'dbo.SHOP_PRODUCT', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SHOP_PRODUCT (
        product_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_SHOP_PRODUCT_product_id DEFAULT NEWSEQUENTIALID(),
        organization_id UNIQUEIDENTIFIER NOT NULL,
        name NVARCHAR(200) NOT NULL,
        description NVARCHAR(MAX) NULL,
        price DECIMAL(12,2) NULL,
        available BIT NOT NULL CONSTRAINT DF_SHOP_PRODUCT_available DEFAULT 1,
        created_at DATETIME2(0) NOT NULL CONSTRAINT DF_SHOP_PRODUCT_created_at DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_SHOP_PRODUCT PRIMARY KEY (product_id),
        CONSTRAINT FK_SHOP_PRODUCT_organization_id FOREIGN KEY (organization_id) REFERENCES dbo.ORGANIZATION(organization_id)
    );
    CREATE INDEX IX_SHOP_PRODUCT_organization_id ON dbo.SHOP_PRODUCT(organization_id);
END;
""";
        await db.Database.ExecuteSqlRawAsync(sql, ct);

        // v2.6: direct chat between accounts. Creates the tables only when missing.
        const string chatSql = """
IF OBJECT_ID(N'dbo.CHAT_CONVERSATION', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CHAT_CONVERSATION (
        conversation_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_CHAT_CONVERSATION_conversation_id DEFAULT NEWSEQUENTIALID(),
        user_low_id UNIQUEIDENTIFIER NOT NULL,
        user_high_id UNIQUEIDENTIFIER NOT NULL,
        created_at DATETIME2(0) NOT NULL CONSTRAINT DF_CHAT_CONVERSATION_created_at DEFAULT SYSUTCDATETIME(),
        last_message_at DATETIME2(0) NULL,
        CONSTRAINT PK_CHAT_CONVERSATION PRIMARY KEY (conversation_id),
        CONSTRAINT UQ_CHAT_CONVERSATION_pair UNIQUE (user_low_id, user_high_id)
    );
END;
IF OBJECT_ID(N'dbo.CHAT_MESSAGE', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CHAT_MESSAGE (
        message_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_CHAT_MESSAGE_message_id DEFAULT NEWSEQUENTIALID(),
        conversation_id UNIQUEIDENTIFIER NOT NULL,
        sender_id UNIQUEIDENTIFIER NOT NULL,
        body NVARCHAR(2000) NOT NULL,
        sent_at DATETIME2(0) NOT NULL CONSTRAINT DF_CHAT_MESSAGE_sent_at DEFAULT SYSUTCDATETIME(),
        read_at DATETIME2(0) NULL,
        CONSTRAINT PK_CHAT_MESSAGE PRIMARY KEY (message_id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_CHAT_CONVERSATION_user_low_id')
    ALTER TABLE dbo.CHAT_CONVERSATION ADD CONSTRAINT FK_CHAT_CONVERSATION_user_low_id FOREIGN KEY (user_low_id) REFERENCES dbo.USER_ACCOUNT(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_CHAT_CONVERSATION_user_high_id')
    ALTER TABLE dbo.CHAT_CONVERSATION ADD CONSTRAINT FK_CHAT_CONVERSATION_user_high_id FOREIGN KEY (user_high_id) REFERENCES dbo.USER_ACCOUNT(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_CHAT_MESSAGE_conversation_id')
    ALTER TABLE dbo.CHAT_MESSAGE ADD CONSTRAINT FK_CHAT_MESSAGE_conversation_id FOREIGN KEY (conversation_id) REFERENCES dbo.CHAT_CONVERSATION(conversation_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_CHAT_MESSAGE_sender_id')
    ALTER TABLE dbo.CHAT_MESSAGE ADD CONSTRAINT FK_CHAT_MESSAGE_sender_id FOREIGN KEY (sender_id) REFERENCES dbo.USER_ACCOUNT(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CHAT_CONVERSATION_user_low_id' AND object_id = OBJECT_ID(N'dbo.CHAT_CONVERSATION'))
    CREATE INDEX IX_CHAT_CONVERSATION_user_low_id ON dbo.CHAT_CONVERSATION(user_low_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CHAT_CONVERSATION_user_high_id' AND object_id = OBJECT_ID(N'dbo.CHAT_CONVERSATION'))
    CREATE INDEX IX_CHAT_CONVERSATION_user_high_id ON dbo.CHAT_CONVERSATION(user_high_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CHAT_MESSAGE_conversation_id' AND object_id = OBJECT_ID(N'dbo.CHAT_MESSAGE'))
    CREATE INDEX IX_CHAT_MESSAGE_conversation_id ON dbo.CHAT_MESSAGE(conversation_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CHAT_MESSAGE_sender_id' AND object_id = OBJECT_ID(N'dbo.CHAT_MESSAGE'))
    CREATE INDEX IX_CHAT_MESSAGE_sender_id ON dbo.CHAT_MESSAGE(sender_id);
""";
        await db.Database.ExecuteSqlRawAsync(chatSql, ct);

        // v2.11: weekdays a volunteer is usually free.
        const string availableDaysSql = """
IF COL_LENGTH(N'dbo.VOLUNTEER_PROFILE', N'available_days') IS NULL
    ALTER TABLE dbo.VOLUNTEER_PROFILE ADD available_days NVARCHAR(100) NULL;
""";
        await db.Database.ExecuteSqlRawAsync(availableDaysSql, ct);

        // v2.7: role-restricted communities. Adds the column and its check only when missing.
        // The column and the constraint that references it run as separate batches: SQL Server
        // compiles a whole batch before running it, so a batch that both adds a column and
        // references it fails with "Invalid column name" on a database that predates the column.
        const string communityColumnSql = """
IF COL_LENGTH(N'dbo.COMMUNITY', N'audience_role') IS NULL
    ALTER TABLE dbo.COMMUNITY ADD audience_role NVARCHAR(50) NULL;
""";
        await db.Database.ExecuteSqlRawAsync(communityColumnSql, ct);

        const string communityConstraintSql = """
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_COMMUNITY_audience_role')
    ALTER TABLE dbo.COMMUNITY ADD CONSTRAINT CK_COMMUNITY_audience_role CHECK (audience_role IN (N'disabled_user', N'volunteer', N'association', N'company', N'shop'));
""";
        await db.Database.ExecuteSqlRawAsync(communityConstraintSql, ct);

        // v2.8: employment preferences, job skills and job social tables. Creates tables only when missing.
        const string jobSocialSql = """
IF OBJECT_ID(N'dbo.EMPLOYMENT_PREFERENCE', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.EMPLOYMENT_PREFERENCE (
        user_id UNIQUEIDENTIFIER NOT NULL,
        work_arrangement NVARCHAR(50) NULL,
        employment_type NVARCHAR(50) NULL,
        shift_type NVARCHAR(50) NULL,
        extra_accommodations NVARCHAR(MAX) NULL,
        updated_at DATETIME2(0) NOT NULL CONSTRAINT DF_EMPLOYMENT_PREFERENCE_updated_at DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_EMPLOYMENT_PREFERENCE PRIMARY KEY (user_id),
        CONSTRAINT CK_EMPLOYMENT_PREFERENCE_work_arrangement CHECK (work_arrangement IN (N'remote', N'onsite', N'hybrid')),
        CONSTRAINT CK_EMPLOYMENT_PREFERENCE_employment_type CHECK (employment_type IN (N'full_time', N'part_time', N'internship')),
        CONSTRAINT CK_EMPLOYMENT_PREFERENCE_shift_type CHECK (shift_type IN (N'day', N'evening', N'night', N'flexible'))
    );
END;
IF OBJECT_ID(N'dbo.EMPLOYMENT_PREFERENCE_ACCOMMODATION', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.EMPLOYMENT_PREFERENCE_ACCOMMODATION (
        user_id UNIQUEIDENTIFIER NOT NULL,
        accommodation_id INT NOT NULL,
        CONSTRAINT PK_EMPLOYMENT_PREFERENCE_ACCOMMODATION PRIMARY KEY (user_id, accommodation_id)
    );
END;
IF OBJECT_ID(N'dbo.JOB_SKILL', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.JOB_SKILL (
        job_id UNIQUEIDENTIFIER NOT NULL,
        skill_id INT NOT NULL,
        CONSTRAINT PK_JOB_SKILL PRIMARY KEY (job_id, skill_id)
    );
END;
IF OBJECT_ID(N'dbo.JOB_REACTION', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.JOB_REACTION (
        job_id UNIQUEIDENTIFIER NOT NULL,
        user_id UNIQUEIDENTIFIER NOT NULL,
        reaction_type NVARCHAR(50) NOT NULL,
        CONSTRAINT PK_JOB_REACTION PRIMARY KEY (job_id, user_id)
    );
END;
IF OBJECT_ID(N'dbo.JOB_COMMENT', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.JOB_COMMENT (
        comment_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_JOB_COMMENT_comment_id DEFAULT NEWSEQUENTIALID(),
        job_id UNIQUEIDENTIFIER NOT NULL,
        author_id UNIQUEIDENTIFIER NOT NULL,
        body NVARCHAR(MAX) NOT NULL,
        moderation_status NVARCHAR(50) NOT NULL,
        created_at DATETIME2(0) NOT NULL CONSTRAINT DF_JOB_COMMENT_created_at DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_JOB_COMMENT PRIMARY KEY (comment_id)
    );
END;
IF OBJECT_ID(N'dbo.JOB_REPOST', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.JOB_REPOST (
        job_id UNIQUEIDENTIFIER NOT NULL,
        user_id UNIQUEIDENTIFIER NOT NULL,
        comment NVARCHAR(1000) NULL,
        created_at DATETIME2(0) NOT NULL CONSTRAINT DF_JOB_REPOST_created_at DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_JOB_REPOST PRIMARY KEY (job_id, user_id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_EMPLOYMENT_PREFERENCE_user_id')
    ALTER TABLE dbo.EMPLOYMENT_PREFERENCE ADD CONSTRAINT FK_EMPLOYMENT_PREFERENCE_user_id FOREIGN KEY (user_id) REFERENCES dbo.USER_ACCOUNT(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_EMPLOYMENT_PREFERENCE_ACCOMMODATION_user_id')
    ALTER TABLE dbo.EMPLOYMENT_PREFERENCE_ACCOMMODATION ADD CONSTRAINT FK_EMPLOYMENT_PREFERENCE_ACCOMMODATION_user_id FOREIGN KEY (user_id) REFERENCES dbo.EMPLOYMENT_PREFERENCE(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_EMPLOYMENT_PREFERENCE_ACCOMMODATION_accommodation_id')
    ALTER TABLE dbo.EMPLOYMENT_PREFERENCE_ACCOMMODATION ADD CONSTRAINT FK_EMPLOYMENT_PREFERENCE_ACCOMMODATION_accommodation_id FOREIGN KEY (accommodation_id) REFERENCES dbo.ACCOMMODATION(accommodation_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_JOB_SKILL_job_id')
    ALTER TABLE dbo.JOB_SKILL ADD CONSTRAINT FK_JOB_SKILL_job_id FOREIGN KEY (job_id) REFERENCES dbo.JOB(job_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_JOB_SKILL_skill_id')
    ALTER TABLE dbo.JOB_SKILL ADD CONSTRAINT FK_JOB_SKILL_skill_id FOREIGN KEY (skill_id) REFERENCES dbo.SKILL(skill_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_JOB_REACTION_job_id')
    ALTER TABLE dbo.JOB_REACTION ADD CONSTRAINT FK_JOB_REACTION_job_id FOREIGN KEY (job_id) REFERENCES dbo.JOB(job_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_JOB_REACTION_user_id')
    ALTER TABLE dbo.JOB_REACTION ADD CONSTRAINT FK_JOB_REACTION_user_id FOREIGN KEY (user_id) REFERENCES dbo.USER_ACCOUNT(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_JOB_COMMENT_job_id')
    ALTER TABLE dbo.JOB_COMMENT ADD CONSTRAINT FK_JOB_COMMENT_job_id FOREIGN KEY (job_id) REFERENCES dbo.JOB(job_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_JOB_COMMENT_author_id')
    ALTER TABLE dbo.JOB_COMMENT ADD CONSTRAINT FK_JOB_COMMENT_author_id FOREIGN KEY (author_id) REFERENCES dbo.USER_ACCOUNT(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_JOB_REPOST_job_id')
    ALTER TABLE dbo.JOB_REPOST ADD CONSTRAINT FK_JOB_REPOST_job_id FOREIGN KEY (job_id) REFERENCES dbo.JOB(job_id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_JOB_REPOST_user_id')
    ALTER TABLE dbo.JOB_REPOST ADD CONSTRAINT FK_JOB_REPOST_user_id FOREIGN KEY (user_id) REFERENCES dbo.USER_ACCOUNT(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_EMPLOYMENT_PREFERENCE_ACCOMMODATION_accommodation_id' AND object_id = OBJECT_ID(N'dbo.EMPLOYMENT_PREFERENCE_ACCOMMODATION'))
    CREATE INDEX IX_EMPLOYMENT_PREFERENCE_ACCOMMODATION_accommodation_id ON dbo.EMPLOYMENT_PREFERENCE_ACCOMMODATION(accommodation_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_JOB_SKILL_skill_id' AND object_id = OBJECT_ID(N'dbo.JOB_SKILL'))
    CREATE INDEX IX_JOB_SKILL_skill_id ON dbo.JOB_SKILL(skill_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_JOB_REACTION_user_id' AND object_id = OBJECT_ID(N'dbo.JOB_REACTION'))
    CREATE INDEX IX_JOB_REACTION_user_id ON dbo.JOB_REACTION(user_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_JOB_COMMENT_job_id' AND object_id = OBJECT_ID(N'dbo.JOB_COMMENT'))
    CREATE INDEX IX_JOB_COMMENT_job_id ON dbo.JOB_COMMENT(job_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_JOB_COMMENT_author_id' AND object_id = OBJECT_ID(N'dbo.JOB_COMMENT'))
    CREATE INDEX IX_JOB_COMMENT_author_id ON dbo.JOB_COMMENT(author_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_JOB_REPOST_user_id' AND object_id = OBJECT_ID(N'dbo.JOB_REPOST'))
    CREATE INDEX IX_JOB_REPOST_user_id ON dbo.JOB_REPOST(user_id);
"""+ "\n" + """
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
""";
        await db.Database.ExecuteSqlRawAsync(jobSocialSql, ct);

        // v2.9: account statuses "banned" and "deleted". Only rewrites the constraint when it does not allow them yet.
        const string accountStatusSql = """
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_USER_ACCOUNT_account_status' AND definition NOT LIKE N'%banned%')
BEGIN
    ALTER TABLE dbo.USER_ACCOUNT DROP CONSTRAINT CK_USER_ACCOUNT_account_status;
    ALTER TABLE dbo.USER_ACCOUNT ADD CONSTRAINT CK_USER_ACCOUNT_account_status CHECK (account_status IN (N'active', N'pending_approval', N'suspended', N'banned', N'deleted'));
END;
""";
        await db.Database.ExecuteSqlRawAsync(accountStatusSql, ct);

        // v2.11: safety reports may name a user without a help request, one live offer per volunteer and request,
        // and an append-only audit log. The unique index is only created when no duplicate offers exist.
        const string v211Sql = """
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.SAFETY_REPORT') AND name = N'request_id' AND is_nullable = 0)
    ALTER TABLE dbo.SAFETY_REPORT ALTER COLUMN request_id UNIQUEIDENTIFIER NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HELP_OFFER_request_volunteer' AND object_id = OBJECT_ID(N'dbo.HELP_OFFER'))
   AND NOT EXISTS (SELECT 1 FROM dbo.HELP_OFFER WHERE status <> N'withdrawn' GROUP BY request_id, volunteer_id HAVING COUNT(*) > 1)
    CREATE UNIQUE INDEX UX_HELP_OFFER_request_volunteer ON dbo.HELP_OFFER(request_id, volunteer_id) WHERE status <> N'withdrawn';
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
IF OBJECT_ID(N'dbo.TR_ADMIN_AUDIT_immutable', N'TR') IS NULL
    EXEC(N'CREATE TRIGGER dbo.TR_ADMIN_AUDIT_immutable ON dbo.ADMIN_AUDIT AFTER UPDATE, DELETE AS BEGIN THROW 51000, N''ADMIN_AUDIT is append-only.'', 1; END');
""";
        await db.Database.ExecuteSqlRawAsync(v211Sql, ct);
    }
}
