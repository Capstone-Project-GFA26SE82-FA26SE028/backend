SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.PaymentCollectionBill', N'PaymentId') IS NULL
BEGIN
    ALTER TABLE dbo.PaymentCollectionBill ADD PaymentId uniqueidentifier NULL;
END;

IF COL_LENGTH(N'dbo.PaymentCollectionAttempt', N'CashShiftId') IS NULL
BEGIN
    ALTER TABLE dbo.PaymentCollectionAttempt ADD CashShiftId uniqueidentifier NULL;
END;

IF COL_LENGTH(N'dbo.PaymentCollectionAttempt', N'CreatedByRef') IS NULL
BEGIN
    ALTER TABLE dbo.PaymentCollectionAttempt ADD CreatedByRef uniqueidentifier NULL;
END;

IF COL_LENGTH(N'dbo.PaymentCollectionAttempt', N'ExpiresAt') IS NULL
BEGIN
    ALTER TABLE dbo.PaymentCollectionAttempt ADD ExpiresAt datetime2(7) NULL;
END;

IF COL_LENGTH(N'dbo.PaymentCollectionAttempt', N'VerificationSource') IS NULL
BEGIN
    ALTER TABLE dbo.PaymentCollectionAttempt ADD VerificationSource nvarchar(30) NULL;
END;

IF COL_LENGTH(N'dbo.PaymentCollectionAttempt', N'ReconciliationReason') IS NULL
BEGIN
    ALTER TABLE dbo.PaymentCollectionAttempt ADD ReconciliationReason nvarchar(300) NULL;
END;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_PaymentCollectionBill_Payment')
BEGIN
    ALTER TABLE dbo.PaymentCollectionBill WITH CHECK ADD CONSTRAINT FK_PaymentCollectionBill_Payment
        FOREIGN KEY (PaymentId) REFERENCES dbo.Payment(PaymentId);
END;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_PaymentCollectionAttempt_CashShift')
BEGIN
    ALTER TABLE dbo.PaymentCollectionAttempt WITH CHECK ADD CONSTRAINT FK_PaymentCollectionAttempt_CashShift
        FOREIGN KEY (CashShiftId) REFERENCES dbo.CashShift(CashShiftId);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PaymentCollectionBill') AND name = N'UX_CollectionBill_Payment')
BEGIN
    EXEC(N'CREATE UNIQUE INDEX UX_CollectionBill_Payment ON dbo.PaymentCollectionBill(PaymentId) WHERE PaymentId IS NOT NULL;');
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PaymentCollectionAttempt') AND name = N'UX_CollectionAttempt_Paid')
BEGIN
    CREATE UNIQUE INDEX UX_CollectionAttempt_Paid ON dbo.PaymentCollectionAttempt(PaymentCollectionId) WHERE Status = N'Paid';
END;

COMMIT TRANSACTION;
