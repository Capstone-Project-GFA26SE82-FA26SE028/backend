SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

CREATE TABLE dbo.[Bill]
(
    [BillId] uniqueidentifier NOT NULL,
    [RestaurantId] uniqueidentifier NOT NULL,
    [BillNumber] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [CustomerRef] uniqueidentifier NULL,
    [Status] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [SubTotal] decimal(18,2) NOT NULL,
    [DiscountAmount] decimal(18,2) NOT NULL,
    [VatRateSnapshot] decimal(9,6) NOT NULL,
    [ServiceRateSnapshot] decimal(9,6) NOT NULL,
    [VatAmount] decimal(18,2) NOT NULL,
    [ServiceAmount] decimal(18,2) NOT NULL,
    [TotalAmount] decimal(18,2) NOT NULL,
    [Currency] char(3) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [PrebillPrintedAt] datetime NULL,
    [PaidAt] datetime NULL,
    [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_Bill_CreatedAt] DEFAULT (SYSUTCDATETIME()),
    [Version] timestamp NOT NULL
);
GO

CREATE TABLE dbo.[BillAdjustment]
(
    [BillAdjustmentId] uniqueidentifier NOT NULL,
    [BillId] uniqueidentifier NOT NULL,
    [VoucherId] uniqueidentifier NULL,
    [PromotionId] uniqueidentifier NULL,
    [Type] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [Amount] decimal(18,2) NOT NULL,
    [RuleSnapshot] nvarchar(max) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [ActorUserRef] uniqueidentifier NULL,
    [Reason] nvarchar(1000) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[BillCheckout]
(
    [CheckoutId] uniqueidentifier NOT NULL,
    [BillId] uniqueidentifier NULL,
    [TableSessionRef] uniqueidentifier NOT NULL,
    [SourceHash] char(64) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [Status] varchar(20) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [CreatedAt] datetime2(7) NOT NULL,
    [ReleasedAt] datetime2(7) NULL,
    [RestaurantId] uniqueidentifier NULL,
    [CashRegisterId] uniqueidentifier NULL,
    [SubmittedAt] datetime2(7) NULL,
    [PreparedByRef] uniqueidentifier NULL,
    [PreparedAt] datetime2(7) NULL,
    [PresentedAt] datetime2(7) NULL
);
GO

CREATE TABLE dbo.[BillLine]
(
    [BillLineId] uniqueidentifier NOT NULL,
    [BillId] uniqueidentifier NOT NULL,
    [OrderItemRef] uniqueidentifier NOT NULL,
    [TableSessionRef] uniqueidentifier NOT NULL,
    [OriginalTableRef] uniqueidentifier NOT NULL,
    [ComboGroupRef] uniqueidentifier NULL,
    [ItemSnapshot] nvarchar(max) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [Quantity] decimal(18,6) NOT NULL,
    [UnitPriceSnapshot] decimal(18,2) NOT NULL,
    [DiscountAllocated] decimal(18,2) NOT NULL,
    [VatAllocated] decimal(18,2) NOT NULL,
    [ServiceAllocated] decimal(18,2) NOT NULL,
    [CogsSnapshot] decimal(18,2) NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[CashHandover]
(
    [PaymentId] uniqueidentifier NOT NULL,
    [WaiterUserRef] uniqueidentifier NOT NULL,
    [CashierUserRef] uniqueidentifier NULL,
    [CollectedAt] datetime NOT NULL,
    [ConfirmedAt] datetime NULL,
    [ConfirmedAmount] decimal(18,2) NULL,
    [Status] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[CashMovement]
(
    [CashMovementId] uniqueidentifier NOT NULL,
    [CashShiftId] uniqueidentifier NOT NULL,
    [PaymentId] uniqueidentifier NULL,
    [Type] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [SignedAmount] decimal(18,2) NOT NULL,
    [Reason] nvarchar(1000) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [PostedAt] datetime NOT NULL,
    [IdempotencyKey] varchar(128) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[CashRegister]
(
    [CashRegisterId] uniqueidentifier NOT NULL,
    [RestaurantId] uniqueidentifier NOT NULL,
    [Code] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_CashRegister_CreatedAt] DEFAULT (SYSUTCDATETIME())
);
GO

CREATE TABLE dbo.[CashShift]
(
    [CashShiftId] uniqueidentifier NOT NULL,
    [CashRegisterId] uniqueidentifier NOT NULL,
    [CashierUserRef] uniqueidentifier NOT NULL,
    [OpeningCash] decimal(18,2) NOT NULL,
    [OpenedAt] datetime NOT NULL,
    [ClosedAt] datetime NULL,
    [Status] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[DiscountLimit]
(
    [DiscountLimitId] uniqueidentifier NOT NULL,
    [RoleRef] uniqueidentifier NULL,
    [UserRef] uniqueidentifier NULL,
    [LimitType] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [MaximumValue] decimal(18,2) NOT NULL,
    [EffectiveFrom] datetime NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[ElectronicInvoice]
(
    [ElectronicInvoiceId] uniqueidentifier NOT NULL,
    [BillId] uniqueidentifier NOT NULL,
    [CompanyName] nvarchar(255) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [TaxCode] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [Address] nvarchar(500) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [Email] nvarchar(320) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [ProviderReference] varchar(255) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [Status] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [IssuedAt] datetime NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[OnlinePayments]
(
    [OrderId] uniqueidentifier NOT NULL,
    [RestaurantId] uniqueidentifier NOT NULL,
    [CustomerUserId] uniqueidentifier NOT NULL,
    [ProviderOrderCode] bigint NOT NULL,
    [Amount] decimal(18,2) NOT NULL,
    [ReportSnapshot] nvarchar(max) NULL,
    [Status] nvarchar(30) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [LinkId] nvarchar(100) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [CheckoutUrl] nvarchar(2048) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [ExpiresAt] datetime2(7) NOT NULL,
    [PaidAt] datetime2(7) NULL,
    [TransactionReference] nvarchar(255) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [RefundReason] nvarchar(1000) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [RefundReference] nvarchar(255) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [RefundEvidence] nvarchar(2048) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [RefundVerifiedBy] uniqueidentifier NULL,
    [RefundedAt] datetime2(7) NULL
);
GO

CREATE TABLE dbo.[Payment]
(
    [PaymentId] uniqueidentifier NOT NULL,
    [BillId] uniqueidentifier NOT NULL,
    [CashShiftId] uniqueidentifier NOT NULL,
    [MethodCode] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [Status] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [Amount] decimal(18,2) NOT NULL,
    [CashReceived] decimal(18,2) NULL,
    [ChangeAmount] decimal(18,2) NULL,
    [ProviderPaymentLinkId] varchar(100) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [ProviderCheckoutUrl] nvarchar(2048) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [ProviderQrCode] nvarchar(max) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [ProviderOrderCode] varchar(100) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [ProviderTransactionId] varchar(255) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [IdempotencyKey] varchar(128) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [ExpiredAt] datetime NULL,
    [PaidAt] datetime NULL,
    [VerificationSource] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [ConfirmedByRef] uniqueidentifier NULL,
    [EvidenceUrl] nvarchar(2048) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[PaymentMethod]
(
    [MethodCode] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [IsEnabled] bit NOT NULL
);
GO

CREATE TABLE dbo.[PaymentProviderConfig]
(
    [Enabled] bit NOT NULL,
    [ReturnUrl] nvarchar(2048) NOT NULL,
    [CancelUrl] nvarchar(2048) NOT NULL,
    [PaymentProviderConfigId] uniqueidentifier NOT NULL,
    [Provider] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [ClientId] varchar(255) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [SecretReference] varchar(max) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [WebhookUrl] nvarchar(2048) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [IsVerified] bit NOT NULL,
    [RestaurantId] uniqueidentifier NOT NULL
);
GO

CREATE TABLE dbo.[PaymentWebhook]
(
    [PaymentWebhookId] uniqueidentifier NOT NULL,
    [PaymentId] uniqueidentifier NULL,
    [Provider] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [DedupeKey] varchar(128) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [PayloadHash] varchar(64) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [SignatureValid] bit NOT NULL,
    [ReceivedAt] datetime NOT NULL,
    [ProcessedAt] datetime NULL,
    [ProcessingStatus] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO


CREATE TABLE dbo.[Promotion]
(
    [PromotionId] uniqueidentifier NOT NULL,
    [PromotionName] nvarchar(255) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [DiscountType] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [Type] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [DiscountValue] decimal(18,2) NOT NULL,
    [UsageLimit] int NULL,
    [MinimumSpend] decimal(18,2) NULL,
    [StartAt] datetime NOT NULL,
    [EndAt] datetime NULL,
    [IsActive] bit NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[PromotionTarget]
(
    [PromotionTargetId] uniqueidentifier NOT NULL,
    [PromotionId] uniqueidentifier NOT NULL,
    [ItemRef] uniqueidentifier NULL,
    [CategoryRef] uniqueidentifier NULL,
    [Role] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [RequiredQuantity] decimal(18,6) NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[ReceiptPrint]
(
    [ReceiptPrintId] uniqueidentifier NOT NULL,
    [BillId] uniqueidentifier NOT NULL,
    [Type] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [CopyNumber] int NOT NULL,
    [PrintedByRef] uniqueidentifier NOT NULL,
    [PrintedAt] datetime NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[Refund]
(
    [RefundId] uniqueidentifier NOT NULL,
    [PaymentId] uniqueidentifier NOT NULL,
    [Amount] decimal(18,2) NOT NULL,
    [Status] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [Reason] nvarchar(1000) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [IdempotencyKey] varchar(128) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [CompletedAt] datetime NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[RefundLine]
(
    [RefundLineId] uniqueidentifier NOT NULL,
    [BillLineId] uniqueidentifier NOT NULL,
    [RefundId] uniqueidentifier NOT NULL,
    [Amount] decimal(18,2) NOT NULL,
    [Quantity] decimal(18,6) NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[ShiftReport]
(
    [ShiftReportId] uniqueidentifier NOT NULL,
    [CashShiftId] uniqueidentifier NOT NULL,
    [ExpectedCash] decimal(18,2) NOT NULL,
    [ActualCash] decimal(18,2) NOT NULL,
    [CashHandleOver] decimal(18,2) NOT NULL,
    [DifferenceReason] nvarchar(1000) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
    [ClosedAt] datetime NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[TaxFeePolicy]
(
    [TaxFeePolicyId] uniqueidentifier NOT NULL,
    [Version] int NOT NULL,
    [VatRate] decimal(9,6) NOT NULL,
    [ServiceRate] decimal(9,6) NOT NULL,
    [ServiceEnabled] bit NOT NULL,
    [EffectiveFrom] datetime NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[Voucher]
(
    [VoucherId] uniqueidentifier NOT NULL,
    [NormalizedVoucherCode] varchar(100) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [DiscountType] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [DiscountValue] decimal(18,2) NOT NULL,
    [MaximumDiscount] decimal(18,2) NULL,
    [UsageLimit] int NULL,
    [StartAt] datetime NOT NULL,
    [EndAt] datetime NULL,
    [IsActive] bit NOT NULL,
    [Version] timestamp NOT NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE TABLE dbo.[VoucherRedemption]
(
    [VoucherRedemptionId] uniqueidentifier NOT NULL,
    [VoucherId] uniqueidentifier NOT NULL,
    [BillId] uniqueidentifier NOT NULL,
    [Status] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    [ReservedUntil] datetime NULL,
    [CommittedAt] datetime NULL,
    [RestaurantId] uniqueidentifier NULL
);
GO

CREATE NONCLUSTERED INDEX [IX_Bill_RestaurantIsolation] ON dbo.[Bill] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[Bill] ADD CONSTRAINT [PK_Bill] PRIMARY KEY CLUSTERED ([BillId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_BillAdjustment_RestaurantIsolation] ON dbo.[BillAdjustment] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[BillAdjustment] ADD CONSTRAINT [PK_BillAdjustment] PRIMARY KEY CLUSTERED ([BillAdjustmentId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_BillCheckout_RestaurantIsolation] ON dbo.[BillCheckout] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[BillCheckout] ADD CONSTRAINT [PK_BillCheckout] PRIMARY KEY CLUSTERED ([CheckoutId] ASC);
GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_BillCheckout_ActiveSession] ON dbo.[BillCheckout] ([TableSessionRef] ASC) WHERE ([ReleasedAt] IS NULL);
GO

CREATE NONCLUSTERED INDEX [IX_BillLine_RestaurantIsolation] ON dbo.[BillLine] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[BillLine] ADD CONSTRAINT [PK_BillLine] PRIMARY KEY CLUSTERED ([BillLineId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_CashHandover_RestaurantIsolation] ON dbo.[CashHandover] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[CashHandover] ADD CONSTRAINT [PK_CashHandover] PRIMARY KEY CLUSTERED ([PaymentId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_CashMovement_RestaurantIsolation] ON dbo.[CashMovement] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[CashMovement] ADD CONSTRAINT [PK_CashMovement] PRIMARY KEY CLUSTERED ([CashMovementId] ASC);
GO

CREATE UNIQUE NONCLUSTERED INDEX [UX_CashRegister_Restaurant] ON dbo.[CashRegister] ([RestaurantId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_CashRegister_RestaurantIsolation] ON dbo.[CashRegister] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[CashRegister] ADD CONSTRAINT [PK_CashRegister] PRIMARY KEY CLUSTERED ([CashRegisterId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_CashShift_RestaurantIsolation] ON dbo.[CashShift] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[CashShift] ADD CONSTRAINT [PK_CashShift] PRIMARY KEY CLUSTERED ([CashShiftId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_DiscountLimit_RestaurantIsolation] ON dbo.[DiscountLimit] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[DiscountLimit] ADD CONSTRAINT [PK_DiscountLimit] PRIMARY KEY CLUSTERED ([DiscountLimitId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_ElectronicInvoice_RestaurantIsolation] ON dbo.[ElectronicInvoice] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[ElectronicInvoice] ADD CONSTRAINT [PK_ElectronicInvoice] PRIMARY KEY CLUSTERED ([ElectronicInvoiceId] ASC);
GO

CREATE UNIQUE NONCLUSTERED INDEX [IX_OnlinePayments_ProviderOrderCode] ON dbo.[OnlinePayments] ([ProviderOrderCode] ASC);
GO
CREATE UNIQUE NONCLUSTERED INDEX [IX_OnlinePayments_RefundReference] ON dbo.[OnlinePayments] ([RefundReference] ASC) WHERE ([RefundReference] IS NOT NULL);
GO
CREATE NONCLUSTERED INDEX [IX_OnlinePayments_RestaurantIsolation] ON dbo.[OnlinePayments] ([RestaurantId] ASC);
GO
CREATE UNIQUE NONCLUSTERED INDEX [IX_OnlinePayments_TransactionReference] ON dbo.[OnlinePayments] ([TransactionReference] ASC) WHERE ([TransactionReference] IS NOT NULL);
GO
ALTER TABLE dbo.[OnlinePayments] ADD CONSTRAINT [PK__OnlinePa__C3905BCF94488C05] PRIMARY KEY CLUSTERED ([OrderId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_Payment_RestaurantIsolation] ON dbo.[Payment] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[Payment] ADD CONSTRAINT [PK_Payment] PRIMARY KEY CLUSTERED ([PaymentId] ASC);
GO

ALTER TABLE dbo.[PaymentMethod] ADD CONSTRAINT [PK_PaymentMethod] PRIMARY KEY CLUSTERED ([MethodCode] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_PaymentProviderConfig_RestaurantIsolation] ON dbo.[PaymentProviderConfig] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[PaymentProviderConfig] ADD CONSTRAINT [PK_PaymentProviderConfig] PRIMARY KEY CLUSTERED ([PaymentProviderConfigId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_PaymentWebhook_RestaurantIsolation] ON dbo.[PaymentWebhook] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[PaymentWebhook] ADD CONSTRAINT [PK_PaymentWebhook] PRIMARY KEY CLUSTERED ([PaymentWebhookId] ASC);
GO


CREATE NONCLUSTERED INDEX [IX_Promotion_RestaurantIsolation] ON dbo.[Promotion] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[Promotion] ADD CONSTRAINT [PK_Promotion] PRIMARY KEY CLUSTERED ([PromotionId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_PromotionTarget_RestaurantIsolation] ON dbo.[PromotionTarget] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[PromotionTarget] ADD CONSTRAINT [PK_PromotionTarget] PRIMARY KEY CLUSTERED ([PromotionTargetId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_ReceiptPrint_RestaurantIsolation] ON dbo.[ReceiptPrint] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[ReceiptPrint] ADD CONSTRAINT [PK_ReceiptPrint] PRIMARY KEY CLUSTERED ([ReceiptPrintId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_Refund_RestaurantIsolation] ON dbo.[Refund] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[Refund] ADD CONSTRAINT [PK_Refund] PRIMARY KEY CLUSTERED ([RefundId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_RefundLine_RestaurantIsolation] ON dbo.[RefundLine] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[RefundLine] ADD CONSTRAINT [PK_RefundLine] PRIMARY KEY CLUSTERED ([RefundLineId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_ShiftReport_RestaurantIsolation] ON dbo.[ShiftReport] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[ShiftReport] ADD CONSTRAINT [PK_ShiftReport] PRIMARY KEY CLUSTERED ([ShiftReportId] ASC);
GO
ALTER TABLE dbo.[ShiftReport] ADD CONSTRAINT [UQ_ShiftReport_CashShiftId] UNIQUE NONCLUSTERED ([CashShiftId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_TaxFeePolicy_RestaurantIsolation] ON dbo.[TaxFeePolicy] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[TaxFeePolicy] ADD CONSTRAINT [PK_TaxFeePolicy] PRIMARY KEY CLUSTERED ([TaxFeePolicyId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_Voucher_RestaurantIsolation] ON dbo.[Voucher] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[Voucher] ADD CONSTRAINT [PK_Voucher] PRIMARY KEY CLUSTERED ([VoucherId] ASC);
GO

CREATE NONCLUSTERED INDEX [IX_VoucherRedemption_RestaurantIsolation] ON dbo.[VoucherRedemption] ([RestaurantId] ASC);
GO
ALTER TABLE dbo.[VoucherRedemption] ADD CONSTRAINT [PK_VoucherRedemption] PRIMARY KEY CLUSTERED ([VoucherRedemptionId] ASC);
GO

ALTER TABLE dbo.[BillAdjustment] WITH CHECK ADD CONSTRAINT [FK_BillAdjustment_Bill] FOREIGN KEY ([BillId]) REFERENCES dbo.[Bill] ([BillId]);
GO
ALTER TABLE dbo.[BillAdjustment] WITH CHECK ADD CONSTRAINT [FK_BillAdjustment_Promotion] FOREIGN KEY ([PromotionId]) REFERENCES dbo.[Promotion] ([PromotionId]);
GO
ALTER TABLE dbo.[BillAdjustment] WITH CHECK ADD CONSTRAINT [FK_BillAdjustment_Voucher] FOREIGN KEY ([VoucherId]) REFERENCES dbo.[Voucher] ([VoucherId]);
GO
ALTER TABLE dbo.[BillCheckout] WITH CHECK ADD CONSTRAINT [FK_BillCheckout_CashRegister] FOREIGN KEY ([CashRegisterId]) REFERENCES dbo.[CashRegister] ([CashRegisterId]);
GO

ALTER TABLE dbo.[BillCheckout] WITH CHECK ADD CONSTRAINT [FK_BillCheckout_Bill] FOREIGN KEY ([BillId]) REFERENCES dbo.[Bill] ([BillId]);
GO
ALTER TABLE dbo.[BillLine] WITH CHECK ADD CONSTRAINT [FK_BillLine_Bill] FOREIGN KEY ([BillId]) REFERENCES dbo.[Bill] ([BillId]);
GO
ALTER TABLE dbo.[CashHandover] WITH CHECK ADD CONSTRAINT [FK_CashHandover_Payment] FOREIGN KEY ([PaymentId]) REFERENCES dbo.[Payment] ([PaymentId]);
GO
ALTER TABLE dbo.[CashMovement] WITH CHECK ADD CONSTRAINT [FK_CashMovement_CashShift] FOREIGN KEY ([CashShiftId]) REFERENCES dbo.[CashShift] ([CashShiftId]);
GO
ALTER TABLE dbo.[CashMovement] WITH CHECK ADD CONSTRAINT [FK_CashMovement_Payment] FOREIGN KEY ([PaymentId]) REFERENCES dbo.[Payment] ([PaymentId]);
GO
ALTER TABLE dbo.[CashShift] WITH CHECK ADD CONSTRAINT [FK_CashShift_CashRegister] FOREIGN KEY ([CashRegisterId]) REFERENCES dbo.[CashRegister] ([CashRegisterId]);
GO
ALTER TABLE dbo.[ElectronicInvoice] WITH CHECK ADD CONSTRAINT [FK_ElectronicInvoice_Bill] FOREIGN KEY ([BillId]) REFERENCES dbo.[Bill] ([BillId]);
GO
ALTER TABLE dbo.[Payment] WITH CHECK ADD CONSTRAINT [FK_Payment_Bill] FOREIGN KEY ([BillId]) REFERENCES dbo.[Bill] ([BillId]);
GO
ALTER TABLE dbo.[Payment] WITH CHECK ADD CONSTRAINT [FK_Payment_CashShift] FOREIGN KEY ([CashShiftId]) REFERENCES dbo.[CashShift] ([CashShiftId]);
GO
ALTER TABLE dbo.[Payment] WITH CHECK ADD CONSTRAINT [FK_Payment_PaymentMethod] FOREIGN KEY ([MethodCode]) REFERENCES dbo.[PaymentMethod] ([MethodCode]);
GO
ALTER TABLE dbo.[PaymentWebhook] WITH CHECK ADD CONSTRAINT [FK_PaymentWebhook_Payment] FOREIGN KEY ([PaymentId]) REFERENCES dbo.[Payment] ([PaymentId]);
GO
ALTER TABLE dbo.[PromotionTarget] WITH CHECK ADD CONSTRAINT [FK_PromotionTarget_Promotion] FOREIGN KEY ([PromotionId]) REFERENCES dbo.[Promotion] ([PromotionId]);
GO
ALTER TABLE dbo.[ReceiptPrint] WITH CHECK ADD CONSTRAINT [FK_ReceiptPrint_Bill] FOREIGN KEY ([BillId]) REFERENCES dbo.[Bill] ([BillId]);
GO
ALTER TABLE dbo.[Refund] WITH CHECK ADD CONSTRAINT [FK_Refund_Payment] FOREIGN KEY ([PaymentId]) REFERENCES dbo.[Payment] ([PaymentId]);
GO
ALTER TABLE dbo.[RefundLine] WITH CHECK ADD CONSTRAINT [FK_RefundLine_BillLine] FOREIGN KEY ([BillLineId]) REFERENCES dbo.[BillLine] ([BillLineId]);
GO
ALTER TABLE dbo.[RefundLine] WITH CHECK ADD CONSTRAINT [FK_RefundLine_Refund] FOREIGN KEY ([RefundId]) REFERENCES dbo.[Refund] ([RefundId]);
GO
ALTER TABLE dbo.[ShiftReport] WITH CHECK ADD CONSTRAINT [FK_ShiftReport_CashShift] FOREIGN KEY ([CashShiftId]) REFERENCES dbo.[CashShift] ([CashShiftId]);
GO
ALTER TABLE dbo.[VoucherRedemption] WITH CHECK ADD CONSTRAINT [FK_VoucherRedemption_Bill] FOREIGN KEY ([BillId]) REFERENCES dbo.[Bill] ([BillId]);
GO
ALTER TABLE dbo.[VoucherRedemption] WITH CHECK ADD CONSTRAINT [FK_VoucherRedemption_Voucher] FOREIGN KEY ([VoucherId]) REFERENCES dbo.[Voucher] ([VoucherId]);
GO

CREATE UNIQUE INDEX [IX_PaymentProviderConfig_RestaurantId_Provider] ON dbo.[PaymentProviderConfig] ([RestaurantId], [Provider]);
GO

CREATE TABLE dbo.NotificationOutbox (
    NotificationOutboxId uniqueidentifier NOT NULL CONSTRAINT PK_NotificationOutbox PRIMARY KEY,
    RestaurantId uniqueidentifier NOT NULL,
    EventKey nvarchar(200) NOT NULL,
    Payload nvarchar(max) NOT NULL,
    CreatedAt datetime2 NOT NULL,
    NextAttemptAt datetime2 NOT NULL,
    ProcessedAt datetime2 NULL,
    Attempts int NOT NULL,
    LastError nvarchar(100) NULL
);
CREATE UNIQUE INDEX IX_NotificationOutbox_EventKey ON dbo.NotificationOutbox(EventKey);
CREATE INDEX IX_NotificationOutbox_ProcessedAt_NextAttemptAt ON dbo.NotificationOutbox(ProcessedAt, NextAttemptAt);
GO

GO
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

GO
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

GO

-- Durable loyalty work for NEW verified bill settlements only. No historical point backfill.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.LoyaltySettlementOutbox', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LoyaltySettlementOutbox
    (
        BillId uniqueidentifier NOT NULL,
        RestaurantId uniqueidentifier NOT NULL,
        CustomerId uniqueidentifier NOT NULL,
        EligibleAmount decimal(18,2) NOT NULL,
        CreatedAt datetime2 NOT NULL,
        NextAttemptAt datetime2 NOT NULL,
        Attempts int NOT NULL CONSTRAINT DF_LoyaltySettlement_Attempts DEFAULT(0),
        ClaimToken uniqueidentifier NULL,
        CompletedAt datetime2 NULL,
        LastErrorCode nvarchar(64) NULL,
        CONSTRAINT PK_LoyaltySettlementOutbox PRIMARY KEY (BillId),
        CONSTRAINT FK_LoyaltySettlement_Bill FOREIGN KEY (BillId) REFERENCES dbo.Bill(BillId),
        CONSTRAINT CK_LoyaltySettlement_Amount CHECK (EligibleAmount > 0),
        CONSTRAINT CK_LoyaltySettlement_Attempts CHECK (Attempts >= 0)
    );
    CREATE INDEX IX_LoyaltySettlement_Pending ON dbo.LoyaltySettlementOutbox(CompletedAt, NextAttemptAt);
    CREATE INDEX IX_LoyaltySettlement_Restaurant ON dbo.LoyaltySettlementOutbox(RestaurantId);
END;
COMMIT TRANSACTION;

-- Joint invoices for independently served table sessions
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
GO
IF COL_LENGTH(N'dbo.Bill', N'PrimarySessionRef') IS NULL
    ALTER TABLE dbo.Bill ADD PrimarySessionRef uniqueidentifier NULL;
GO
IF OBJECT_ID(N'dbo.JointBill', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.JointBill
    (
        JointBillId uniqueidentifier NOT NULL CONSTRAINT PK_JointBill PRIMARY KEY,
        RestaurantId uniqueidentifier NOT NULL,
        CashShiftId uniqueidentifier NOT NULL,
        ActorUserRef uniqueidentifier NOT NULL,
        PrimarySessionRef uniqueidentifier NOT NULL,
        BillId uniqueidentifier NULL,
        RequestHash varchar(64) NOT NULL,
        PlanJson nvarchar(max) NOT NULL,
        Status varchar(24) NOT NULL,
        CreatedAt datetime2 NOT NULL,
        PrintedAt datetime2 NULL,
        CancelledAt datetime2 NULL,
        CONSTRAINT FK_JointBill_Bill FOREIGN KEY (BillId) REFERENCES dbo.Bill(BillId),
        CONSTRAINT FK_JointBill_CashShift FOREIGN KEY (CashShiftId) REFERENCES dbo.CashShift(CashShiftId),
        CONSTRAINT CK_JointBill_Status CHECK (Status IN ('Preparing', 'Active', 'Cancelling', 'Cancelled')),
        CONSTRAINT CK_JointBill_Plan CHECK (ISJSON(PlanJson) = 1)
    );
    CREATE UNIQUE INDEX IX_JointBill_BillId ON dbo.JointBill(BillId) WHERE BillId IS NOT NULL;
    CREATE INDEX IX_JointBill_RestaurantId ON dbo.JointBill(RestaurantId);
END;
GO
IF COL_LENGTH(N'dbo.BillCheckout', N'JointBillId') IS NULL
BEGIN
    ALTER TABLE dbo.BillCheckout ADD JointBillId uniqueidentifier NULL;
    ALTER TABLE dbo.BillCheckout ADD CONSTRAINT FK_BillCheckout_JointBill
        FOREIGN KEY (JointBillId) REFERENCES dbo.JointBill(JointBillId);
    CREATE INDEX IX_BillCheckout_JointBillId ON dbo.BillCheckout(JointBillId);
END;
GO
