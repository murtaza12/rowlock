-- Dev only: a developer tried an index locally with a migration that never got committed.
-- The table change is real; the history row is what EF would have written.
CREATE INDEX [IX_Orders_CreatedAt_Temp] ON [Orders] ([CreatedAt]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261125170000_TempIndexTest', N'10.0.15');
GO
