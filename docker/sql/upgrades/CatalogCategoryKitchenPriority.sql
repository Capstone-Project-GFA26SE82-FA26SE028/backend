SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
GO
IF COL_LENGTH(N'dbo.Category', N'KitchenPriority') IS NULL
BEGIN
    ALTER TABLE dbo.[Category]
        ADD [KitchenPriority] int NOT NULL CONSTRAINT [DF_Category_KitchenPriority] DEFAULT (0);
END;
GO
IF OBJECT_ID(N'dbo.CK_Category_KitchenPriority', N'C') IS NULL
BEGIN
    UPDATE dbo.[Category]
    SET [KitchenPriority] = 0
    WHERE [KitchenPriority] < 0;

    ALTER TABLE dbo.[Category]
        WITH CHECK ADD CONSTRAINT [CK_Category_KitchenPriority] CHECK ([KitchenPriority] >= 0);
END;
GO
