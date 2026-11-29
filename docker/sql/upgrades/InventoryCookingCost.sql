SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.StockMovement', N'KitchenTaskRef') IS NULL
BEGIN
    ALTER TABLE dbo.StockMovement ADD KitchenTaskRef uniqueidentifier NULL;
END;

IF COL_LENGTH(N'dbo.StockMovement', N'CookingCostSnapshot') IS NULL
BEGIN
    ALTER TABLE dbo.StockMovement ADD CookingCostSnapshot decimal(24,8) NULL;
END;

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.StockMovement') AND name = N'IX_StockMovement_KitchenTaskRef_StockMovementId'
)
BEGIN
    EXEC(N'CREATE INDEX IX_StockMovement_KitchenTaskRef_StockMovementId ON dbo.StockMovement (KitchenTaskRef, StockMovementId);');
END;

COMMIT TRANSACTION;
