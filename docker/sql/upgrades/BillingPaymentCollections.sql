SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.PaymentCollection',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[PaymentCollection]
    (
        [PaymentCollectionId] uniqueidentifier NOT NULL,
        [RestaurantId] uniqueidentifier NOT NULL,
        [CashShiftId] uniqueidentifier NOT NULL,
        [CreatedByRef] uniqueidentifier NOT NULL,
        [PayerBillId] uniqueidentifier NULL,
        [Code] nvarchar(40) NOT NULL,
        [Status] nvarchar(30) NOT NULL,
        [IdempotencyKey] nvarchar(32) NOT NULL,
        [RequestHash] nvarchar(64) NOT NULL,
        [CreatedAt] datetime2(7) NOT NULL,
        [PaidAt] datetime2(7) NULL,
        CONSTRAINT [PK_PaymentCollection] PRIMARY KEY ([PaymentCollectionId])
    );
END;

IF OBJECT_ID(N'dbo.PaymentCollectionBill',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[PaymentCollectionBill]
    (
        [PaymentCollectionBillId] uniqueidentifier NOT NULL,
        [RestaurantId] uniqueidentifier NOT NULL,
        [PaymentCollectionId] uniqueidentifier NOT NULL,
        [BillId] uniqueidentifier NOT NULL,
        [SubTotal] decimal(18,2) NOT NULL,
        [DiscountAmount] decimal(18,2) NOT NULL,
        [VatAmount] decimal(18,2) NOT NULL,
        [ServiceAmount] decimal(18,2) NOT NULL,
        [TotalAmount] decimal(18,2) NOT NULL,
        [BillHash] nvarchar(64) NOT NULL,
        [BillNumber] nvarchar(50) NOT NULL,
        [RemainingBefore] decimal(18,2) NOT NULL,
        CONSTRAINT [PK_PaymentCollectionBill] PRIMARY KEY ([PaymentCollectionBillId]),
        CONSTRAINT [FK_PaymentCollectionBill_Collection] FOREIGN KEY (PaymentCollectionId) REFERENCES dbo.PaymentCollection(PaymentCollectionId)
    );
END;

IF OBJECT_ID(N'dbo.SponsoredItem',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[SponsoredItem]
    (
        [SponsoredItemId] uniqueidentifier NOT NULL,
        [RestaurantId] uniqueidentifier NOT NULL,
        [PaymentCollectionId] uniqueidentifier NOT NULL,
        [BillLineId] uniqueidentifier NOT NULL,
        [Quantity] decimal(18,6) NOT NULL,
        [SubTotal] decimal(18,2) NOT NULL,
        [DiscountAmount] decimal(18,2) NOT NULL,
        [VatAmount] decimal(18,2) NOT NULL,
        [ServiceAmount] decimal(18,2) NOT NULL,
        [TotalAmount] decimal(18,2) NOT NULL,
        CONSTRAINT [PK_SponsoredItem] PRIMARY KEY ([SponsoredItemId]),
        CONSTRAINT [FK_SponsoredItem_Collection] FOREIGN KEY (PaymentCollectionId) REFERENCES dbo.PaymentCollection(PaymentCollectionId)
    );
END;

IF OBJECT_ID(N'dbo.PaymentCollectionAttempt',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[PaymentCollectionAttempt]
    (
        [PaymentCollectionAttemptId] uniqueidentifier NOT NULL,
        [RestaurantId] uniqueidentifier NOT NULL,
        [PaymentCollectionId] uniqueidentifier NOT NULL,
        [IdempotencyKey] nvarchar(32) NOT NULL,
        [MethodCode] nvarchar(20) NOT NULL,
        [Status] nvarchar(30) NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [CashReceived] decimal(18,2) NULL,
        [ChangeAmount] decimal(18,2) NULL,
        [ProviderOrderCode] bigint NULL,
        [ProviderLinkId] nvarchar(100) NULL,
        [ProviderTransactionId] nvarchar(255) NULL,
        [CheckoutUrl] nvarchar(2048) NULL,
        [QrCode] nvarchar(max) NULL,
        [CreatedAt] datetime2(7) NOT NULL,
        [PaidAt] datetime2(7) NULL,
        CONSTRAINT [PK_PaymentCollectionAttempt] PRIMARY KEY ([PaymentCollectionAttemptId]),
        CONSTRAINT [FK_PaymentCollectionAttempt_Collection] FOREIGN KEY (PaymentCollectionId) REFERENCES dbo.PaymentCollection(PaymentCollectionId)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.PaymentCollection') AND name=N'UX_PaymentCollection_Key')
BEGIN
    CREATE UNIQUE INDEX [UX_PaymentCollection_Key] ON dbo.[PaymentCollection](RestaurantId,IdempotencyKey);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.PaymentCollectionBill') AND name=N'UX_PaymentCollectionBill_Bill')
BEGIN
    CREATE UNIQUE INDEX [UX_PaymentCollectionBill_Bill] ON dbo.[PaymentCollectionBill](PaymentCollectionId,BillId);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.SponsoredItem') AND name=N'UX_SponsoredItem_Line')
BEGIN
    CREATE UNIQUE INDEX [UX_SponsoredItem_Line] ON dbo.[SponsoredItem](PaymentCollectionId,BillLineId);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.PaymentCollectionAttempt') AND name=N'UX_PaymentCollectionAttempt_Key')
BEGIN
    CREATE UNIQUE INDEX [UX_PaymentCollectionAttempt_Key] ON dbo.[PaymentCollectionAttempt](RestaurantId,IdempotencyKey);
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.PaymentCollectionAttempt') AND name=N'UX_PaymentCollectionAttempt_OrderCode')
BEGIN
    CREATE UNIQUE INDEX [UX_PaymentCollectionAttempt_OrderCode] ON dbo.[PaymentCollectionAttempt](ProviderOrderCode) WHERE ProviderOrderCode IS NOT NULL;
END;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.PaymentCollection') AND name = N'FK_PaymentCollection_CashShiftId')
BEGIN
    ALTER TABLE dbo.[PaymentCollection] WITH CHECK ADD CONSTRAINT [FK_PaymentCollection_CashShiftId] FOREIGN KEY ([CashShiftId]) REFERENCES dbo.[CashShift]([CashShiftId]);
END;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.PaymentCollection') AND name = N'FK_PaymentCollection_PayerBillId')
BEGIN
    ALTER TABLE dbo.[PaymentCollection] WITH CHECK ADD CONSTRAINT [FK_PaymentCollection_PayerBillId] FOREIGN KEY ([PayerBillId]) REFERENCES dbo.[Bill]([BillId]);
END;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.PaymentCollectionBill') AND name = N'FK_PaymentCollectionBill_BillId')
BEGIN
    ALTER TABLE dbo.[PaymentCollectionBill] WITH CHECK ADD CONSTRAINT [FK_PaymentCollectionBill_BillId] FOREIGN KEY ([BillId]) REFERENCES dbo.[Bill]([BillId]);
END;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.SponsoredItem') AND name = N'FK_SponsoredItem_BillLineId')
BEGIN
    ALTER TABLE dbo.[SponsoredItem] WITH CHECK ADD CONSTRAINT [FK_SponsoredItem_BillLineId] FOREIGN KEY ([BillLineId]) REFERENCES dbo.[BillLine]([BillLineId]);
END;

COMMIT TRANSACTION;
