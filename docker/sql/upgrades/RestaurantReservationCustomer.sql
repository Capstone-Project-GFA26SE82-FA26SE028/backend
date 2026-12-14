SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.Reservation', N'U') IS NULL
    THROW 51000, 'Reservation table is missing; initialize RestaurantDb before this upgrade.', 1;

IF COL_LENGTH(N'dbo.Reservation', N'CustomerUserRef') IS NULL
BEGIN
    ALTER TABLE dbo.[Reservation]
        ADD [CustomerUserRef] uniqueidentifier NULL;
END;
GO

IF NOT EXISTS
(
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.Reservation')
        AND name = N'IX_Reservation_CustomerUserRef_StartAt'
)
BEGIN
    CREATE NONCLUSTERED INDEX [IX_Reservation_CustomerUserRef_StartAt]
        ON dbo.[Reservation] ([CustomerUserRef] ASC, [StartAt] ASC);
END;
GO
