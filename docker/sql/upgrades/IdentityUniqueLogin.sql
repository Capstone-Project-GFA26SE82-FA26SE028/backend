SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF (SELECT COUNT(*) FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.[User]')
        AND name IN (N'UserName', N'Email')
        AND collation_name = N'SQL_Latin1_General_CP1_CI_AS') <> 2
BEGIN
    THROW 51041, 'Identity login columns must use the expected case-insensitive collation.', 1;
END;

-- Keep the existing accounts intact if the identifiers need reconciliation.
IF EXISTS (SELECT 1 FROM dbo.[User] WITH (TABLOCKX, HOLDLOCK) GROUP BY UserName HAVING COUNT_BIG(*) > 1)
    OR EXISTS (SELECT 1 FROM dbo.[User] GROUP BY Email HAVING COUNT_BIG(*) > 1)
    OR EXISTS (
        SELECT 1 FROM dbo.[User] account
        JOIN dbo.[User] other ON account.UserName = other.Email AND account.UserId <> other.UserId
    )
BEGIN
    THROW 51042, 'Existing Identity usernames or emails conflict. Reconcile them before applying the indexes.', 1;
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.[User]') AND name = N'UX_User_UserName')
BEGIN
    CREATE UNIQUE INDEX UX_User_UserName ON dbo.[User](UserName);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.[User]') AND name = N'UX_User_Email')
BEGIN
    CREATE UNIQUE INDEX UX_User_Email ON dbo.[User](Email);
END;

IF (SELECT COUNT(*) FROM sys.indexes i
    JOIN sys.index_columns k ON k.object_id = i.object_id AND k.index_id = i.index_id AND k.key_ordinal = 1
    JOIN sys.columns c ON c.object_id = k.object_id AND c.column_id = k.column_id
    WHERE i.object_id = OBJECT_ID(N'dbo.[User]')
        AND i.is_unique = 1 AND i.is_disabled = 0 AND i.has_filter = 0 AND i.ignore_dup_key = 0
        AND ((i.name = N'UX_User_UserName' AND c.name = N'UserName') OR (i.name = N'UX_User_Email' AND c.name = N'Email'))
        AND NOT EXISTS (SELECT 1 FROM sys.index_columns extra
            WHERE extra.object_id = i.object_id AND extra.index_id = i.index_id AND extra.key_ordinal > 1)) <> 2
BEGIN
    THROW 51043, 'Identity login unique indexes do not match the expected definitions.', 1;
END;

COMMIT TRANSACTION;
