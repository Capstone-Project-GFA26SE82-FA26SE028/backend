SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.OnlinePayments', N'U') IS NULL
    THROW 51000, 'OnlinePayments is missing. Initialize BillingDb before upgrading.', 1;
IF COL_LENGTH(N'dbo.OnlinePayments', N'ReportSnapshot') IS NULL
    ALTER TABLE dbo.OnlinePayments ADD ReportSnapshot nvarchar(max) NULL;
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.OnlinePayments')
    AND name = N'ReportSnapshot' AND TYPE_NAME(system_type_id) = N'nvarchar' AND max_length = -1 AND is_nullable = 1)
    THROW 51000, 'OnlinePayments.ReportSnapshot must be nullable nvarchar(max).', 1;
COMMIT TRANSACTION;
GO
