SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.KitchenAssignment', N'U') IS NOT NULL
   AND EXISTS (
       SELECT 1
       FROM sys.key_constraints kc
       WHERE kc.parent_object_id = OBJECT_ID(N'dbo.KitchenAssignment')
         AND kc.type = 'PK'
         AND (
             SELECT COUNT(*)
             FROM sys.index_columns ic
             WHERE ic.object_id = kc.parent_object_id
               AND ic.index_id = kc.unique_index_id
         ) = 1
   )
BEGIN
    DECLARE @pkName sysname;
    SELECT @pkName = kc.name
    FROM sys.key_constraints kc
    WHERE kc.parent_object_id = OBJECT_ID(N'dbo.KitchenAssignment')
      AND kc.type = 'PK';

    EXEC(N'ALTER TABLE dbo.[KitchenAssignment] DROP CONSTRAINT [' + @pkName + N'];');
    ALTER TABLE dbo.[KitchenAssignment] ADD CONSTRAINT [PK_KitchenAssignment] PRIMARY KEY CLUSTERED ([KitchenStationId] ASC, [UserRef] ASC);
END;
GO
