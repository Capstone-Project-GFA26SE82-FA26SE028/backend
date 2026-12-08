SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
GO
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = N'Restaurant.Coordinates.Schema',
        @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
    IF @LockResult < 0
        THROW 51000, 'Cannot acquire the Restaurant coordinates upgrade lock.', 1;
    IF OBJECT_ID(N'dbo.[Restaurant]', N'U') IS NULL
        THROW 51000, 'Restaurant is missing. Review the RestaurantDb baseline before upgrading.', 1;

    IF COL_LENGTH(N'dbo.[Restaurant]', N'Latitude') IS NULL
        ALTER TABLE dbo.[Restaurant] ADD [Latitude] decimal(9, 6) NULL;
    IF COL_LENGTH(N'dbo.[Restaurant]', N'Longitude') IS NULL
        ALTER TABLE dbo.[Restaurant] ADD [Longitude] decimal(9, 6) NULL;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
