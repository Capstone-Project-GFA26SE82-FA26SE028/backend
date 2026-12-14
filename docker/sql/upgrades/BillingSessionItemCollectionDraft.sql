SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
GO
IF OBJECT_ID(N'dbo.SessionItemCollectionDraft', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SessionItemCollectionDraft
    (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_SessionItemCollectionDraft PRIMARY KEY,
        RestaurantId uniqueidentifier NOT NULL,
        TableSessionId uniqueidentifier NOT NULL,
        CashShiftId uniqueidentifier NOT NULL,
        CashierId uniqueidentifier NOT NULL,
        RequestHash nvarchar(64) NOT NULL,
        Snapshot nvarchar(max) NOT NULL,
        CreatedAt datetime2 NOT NULL,
        CancelledAt datetime2 NULL
    );

    CREATE UNIQUE INDEX IX_SessionItemCollectionDraft_Active
    ON dbo.SessionItemCollectionDraft(RestaurantId, TableSessionId) WHERE CancelledAt IS NULL;
END;

GO
IF COL_LENGTH('dbo.SessionItemCollectionDraft','PaidAt') IS NULL
BEGIN
    ALTER TABLE dbo.SessionItemCollectionDraft ADD PaidAt datetime2 NULL;
END;
GO
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.SessionItemCollectionDraft')
    AND name = 'IX_SessionItemCollectionDraft_Active' AND filter_definition NOT LIKE '%PaidAt%')
BEGIN
    CREATE UNIQUE INDEX IX_SessionItemCollectionDraft_Active
    ON dbo.SessionItemCollectionDraft(RestaurantId, TableSessionId)
    WHERE CancelledAt IS NULL AND PaidAt IS NULL WITH (DROP_EXISTING = ON);
END;
