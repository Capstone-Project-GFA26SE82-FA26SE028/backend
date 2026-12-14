SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.GoodsReceiptItem', N'PurchaseAmount') IS NULL
BEGIN
    ALTER TABLE dbo.GoodsReceiptItem ADD PurchaseAmount decimal(18,2) NULL;
END;

IF NOT EXISTS (
    SELECT 1
    FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.GoodsReceiptItem', N'U')
        AND name = N'PurchaseAmount'
        AND TYPE_NAME(user_type_id) = N'decimal'
        AND precision = 18
        AND scale = 2
        AND is_nullable = 1
        AND default_object_id = 0
        AND is_computed = 0
)
BEGIN
    THROW 50001, 'GoodsReceiptItem.PurchaseAmount must be nullable decimal(18,2) with no default.', 1;
END;

COMMIT TRANSACTION;
