-- v2.9: two new account statuses, "banned" (permanent admin ban) and "deleted" (erased account, kept as an anonymous tombstone).
-- The only change is the CHECK constraint on USER_ACCOUNT.account_status. No table or column is added, removed or renamed.
-- Idempotent; the API also applies this at startup (SchemaUpgrades).
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_USER_ACCOUNT_account_status' AND definition NOT LIKE N'%banned%')
BEGIN
    ALTER TABLE dbo.USER_ACCOUNT DROP CONSTRAINT CK_USER_ACCOUNT_account_status;
    ALTER TABLE dbo.USER_ACCOUNT ADD CONSTRAINT CK_USER_ACCOUNT_account_status CHECK (account_status IN (N'active', N'pending_approval', N'suspended', N'banned', N'deleted'));
END;
