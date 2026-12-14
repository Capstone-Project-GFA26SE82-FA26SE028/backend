SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
GO
IF COL_LENGTH(N'dbo.Item', N'AllowUnusedReturn') IS NOT NULL
BEGIN
    IF OBJECT_ID(N'dbo.DF_Item_AllowUnusedReturn', N'D') IS NOT NULL
    BEGIN
        ALTER TABLE dbo.[Item] DROP CONSTRAINT [DF_Item_AllowUnusedReturn];
    END;
    ALTER TABLE dbo.[Item] DROP COLUMN [AllowUnusedReturn];
END;
GO
