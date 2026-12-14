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
