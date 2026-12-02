BEGIN TRANSACTION;
ALTER TABLE [Users] ADD [WelcomeName] nvarchar(60) NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261202162034_V2D_UserWelcomeName', N'10.0.15');

COMMIT;
GO

