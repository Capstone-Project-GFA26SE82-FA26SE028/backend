SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
GO
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = N'Ordering.LalamoveDelivery.Schema',
        @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
    IF @LockResult < 0
        THROW 51000, 'Cannot acquire the Ordering Lalamove delivery upgrade lock.', 1;
    IF OBJECT_ID(N'dbo.[Order]', N'U') IS NULL
        THROW 51000, 'Order is missing. Review the OrderingDb baseline before upgrading.', 1;

    IF COL_LENGTH(N'dbo.[Order]', N'FulfillmentType') IS NULL
        ALTER TABLE dbo.[Order] ADD [FulfillmentType] varchar(20) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL CONSTRAINT [DF_Order_FulfillmentType] DEFAULT ('Pickup');
    IF COL_LENGTH(N'dbo.[Order]', N'DeliveryAddress') IS NULL
        ALTER TABLE dbo.[Order] ADD [DeliveryAddress] nvarchar(500) NULL;
    IF COL_LENGTH(N'dbo.[Order]', N'DeliveryLatitude') IS NULL
        ALTER TABLE dbo.[Order] ADD [DeliveryLatitude] decimal(9, 6) NULL;
    IF COL_LENGTH(N'dbo.[Order]', N'DeliveryLongitude') IS NULL
        ALTER TABLE dbo.[Order] ADD [DeliveryLongitude] decimal(9, 6) NULL;
    IF COL_LENGTH(N'dbo.[Order]', N'DeliveryNote') IS NULL
        ALTER TABLE dbo.[Order] ADD [DeliveryNote] nvarchar(500) NULL;
    IF COL_LENGTH(N'dbo.[Order]', N'DeliveryFee') IS NULL
        ALTER TABLE dbo.[Order] ADD [DeliveryFee] decimal(18, 2) NOT NULL CONSTRAINT [DF_Order_DeliveryFee] DEFAULT ((0));

    IF OBJECT_ID(N'dbo.[OrderDelivery]', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.[OrderDelivery]
        (
            [OrderDeliveryId] uniqueidentifier NOT NULL,
            [OrderId] uniqueidentifier NOT NULL,
            [RestaurantId] uniqueidentifier NOT NULL,
            [Provider] varchar(30) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
            [ServiceType] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
            [QuotationId] nvarchar(100) NULL,
            [PickupStopId] nvarchar(100) NULL,
            [DropoffStopId] nvarchar(100) NULL,
            [ExternalOrderId] nvarchar(100) NULL,
            [Status] varchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
            [FeeAmount] decimal(18, 2) NOT NULL CONSTRAINT [DF_OrderDelivery_FeeAmount] DEFAULT ((0)),
            [Currency] varchar(10) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL CONSTRAINT [DF_OrderDelivery_Currency] DEFAULT ('VND'),
            [ShareLink] nvarchar(2048) NULL,
            [DriverId] nvarchar(100) NULL,
            [DriverName] nvarchar(150) NULL,
            [DriverPhone] nvarchar(30) NULL,
            [DriverPlate] nvarchar(50) NULL,
            [LastError] nvarchar(1000) NULL,
            [LastEventTimestamp] bigint NULL,
            [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_OrderDelivery_CreatedAt] DEFAULT (SYSUTCDATETIME()),
            [UpdatedAt] datetime2 NOT NULL CONSTRAINT [DF_OrderDelivery_UpdatedAt] DEFAULT (SYSUTCDATETIME()),
            CONSTRAINT [PK_OrderDelivery] PRIMARY KEY CLUSTERED ([OrderDeliveryId] ASC),
            CONSTRAINT [FK_OrderDelivery_Order] FOREIGN KEY ([OrderId]) REFERENCES dbo.[Order] ([OrderId])
        );
        CREATE UNIQUE NONCLUSTERED INDEX [UX_OrderDelivery_OrderId] ON dbo.[OrderDelivery] ([OrderId] ASC);
        CREATE NONCLUSTERED INDEX [IX_OrderDelivery_ExternalOrderId] ON dbo.[OrderDelivery] ([ExternalOrderId] ASC) WHERE ([ExternalOrderId] IS NOT NULL);
        CREATE NONCLUSTERED INDEX [IX_OrderDelivery_RestaurantIsolation] ON dbo.[OrderDelivery] ([RestaurantId] ASC);
    END

    IF OBJECT_ID(N'dbo.[DeliveryWebhook]', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.[DeliveryWebhook]
        (
            [DeliveryWebhookId] uniqueidentifier NOT NULL,
            [Provider] varchar(30) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
            [EventId] nvarchar(150) NOT NULL,
            [EventType] varchar(100) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
            [ExternalOrderId] nvarchar(100) NULL,
            [EventTimestamp] bigint NULL,
            [Payload] nvarchar(max) NOT NULL,
            [ProcessedAt] datetime2 NOT NULL CONSTRAINT [DF_DeliveryWebhook_ProcessedAt] DEFAULT (SYSUTCDATETIME()),
            CONSTRAINT [PK_DeliveryWebhook] PRIMARY KEY CLUSTERED ([DeliveryWebhookId] ASC)
        );
        CREATE UNIQUE NONCLUSTERED INDEX [UX_DeliveryWebhook_Provider_EventId] ON dbo.[DeliveryWebhook] ([Provider] ASC, [EventId] ASC);
    END

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
