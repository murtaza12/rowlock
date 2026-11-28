-- Production only: a manual hotfix during an incident. Order statuses got longer than 20 characters,
-- so someone widened the column by hand and recorded a migration ID that was never committed to code.
DECLARE @default sysname = (
    SELECT d.name FROM sys.default_constraints d
    JOIN sys.columns c ON c.default_object_id = d.object_id
    WHERE d.parent_object_id = OBJECT_ID(N'[Orders]') AND c.name = N'Status');
IF @default IS NOT NULL EXEC(N'ALTER TABLE [Orders] DROP CONSTRAINT [' + @default + N'];');

ALTER TABLE [Orders] ALTER COLUMN [Status] nvarchar(40) NOT NULL;
ALTER TABLE [Orders] ADD DEFAULT N'' FOR [Status];

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261121083000_HotfixOrderStatusLength', N'10.0.15');
GO
