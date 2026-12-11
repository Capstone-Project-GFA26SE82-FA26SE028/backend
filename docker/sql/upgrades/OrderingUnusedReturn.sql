SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
GO
IF OBJECT_ID(N'dbo.OrderItemReturn', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[OrderItemReturn]
    (
        [OrderItemReturnId] uniqueidentifier NOT NULL,
        [JointBillId] uniqueidentifier NOT NULL,
        [CheckoutId] uniqueidentifier NOT NULL,
        [OrderItemId] uniqueidentifier NOT NULL,
        [TableSessionRef] uniqueidentifier NOT NULL,
        [Quantity] int NOT NULL,
        [Reason] nvarchar(1000) NOT NULL,
        [Status] varchar(30) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
        [InventoryRestockId] uniqueidentifier NULL,
        [InventoryRestocked] bit NOT NULL CONSTRAINT [DF_OrderItemReturn_InventoryRestocked] DEFAULT ((0)),
        [SnapshotJson] nvarchar(max) NOT NULL,
        [CreatedByRef] uniqueidentifier NOT NULL,
        [CreatedAt] datetime2(7) NOT NULL,
        [ReversedByRef] uniqueidentifier NULL,
        [ReversedAt] datetime2(7) NULL,
        [RestaurantId] uniqueidentifier NULL,
        CONSTRAINT [PK_OrderItemReturn] PRIMARY KEY CLUSTERED ([OrderItemReturnId] ASC),
        CONSTRAINT [CK_OrderItemReturn_Quantity] CHECK ([Quantity] > (0)),
        CONSTRAINT [CK_OrderItemReturn_Status] CHECK ([Status] IN ('Committed', 'Reversed')),
        CONSTRAINT [CK_OrderItemReturn_SnapshotJson] CHECK (ISJSON([SnapshotJson]) = (1))
    );
    CREATE UNIQUE NONCLUSTERED INDEX [UX_OrderItemReturn_Bill_Item] ON dbo.[OrderItemReturn] ([JointBillId] ASC, [OrderItemId] ASC);
    CREATE NONCLUSTERED INDEX [IX_OrderItemReturn_OrderItemId] ON dbo.[OrderItemReturn] ([OrderItemId] ASC);
    CREATE NONCLUSTERED INDEX [IX_OrderItemReturn_RestaurantIsolation] ON dbo.[OrderItemReturn] ([RestaurantId] ASC);
    ALTER TABLE dbo.[OrderItemReturn] WITH CHECK ADD CONSTRAINT [FK_OrderItemReturn_OrderItem] FOREIGN KEY ([OrderItemId]) REFERENCES dbo.[OrderItem] ([OrderItemId]);
END;
GO
