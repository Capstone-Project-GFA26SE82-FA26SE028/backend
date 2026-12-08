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
