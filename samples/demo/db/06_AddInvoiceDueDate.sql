BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126094500_AddInvoiceDueDate'
)
BEGIN
    ALTER TABLE [Orders] ADD [InvoiceDueDate] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261126094500_AddInvoiceDueDate'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261126094500_AddInvoiceDueDate', N'10.0.15');
END;

COMMIT;
GO

