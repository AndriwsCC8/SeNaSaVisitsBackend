DECLARE @name sysname =
(
    SELECT name
    FROM sys.default_constraints
    WHERE parent_object_id = OBJECT_ID(N'dbo.notifications', N'U')
      AND COL_NAME(parent_object_id, parent_column_id) = N'created_at'
);

IF @name IS NULL
    THROW 51000, 'Expected default constraint on dbo.notifications.created_at.', 1;

DECLARE @drop nvarchar(300) = N'ALTER TABLE dbo.notifications DROP CONSTRAINT ' + QUOTENAME(@name);
EXEC sys.sp_executesql @drop;

ALTER TABLE dbo.notifications ADD DEFAULT SYSUTCDATETIME() FOR created_at;
