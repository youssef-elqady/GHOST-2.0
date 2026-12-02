BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [Sessions] ADD [SpecialCustomerId] uniqueidentifier NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [Sessions] ADD [UsesSpecialPrice] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [Sales] ADD [CustomerId] uniqueidentifier NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [Sales] ADD [IsSpecialPrice] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [Sales] ADD [SpecialPriceDifference] decimal(18,2) NOT NULL DEFAULT 0.0;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [SaleItems] ADD [NormalUnitPrice] decimal(18,2) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [Products] ADD [SpecialPrice] decimal(18,2) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [DeviceRates] ADD [SpecialHourlyRate] decimal(18,2) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    CREATE TABLE [Customers] (
        [Id] uniqueidentifier NOT NULL,
        [Name] nvarchar(100) NOT NULL,
        [NormalizedName] nvarchar(100) NOT NULL,
        [Phone] nvarchar(30) NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedById] uniqueidentifier NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [UpdatedAt] datetimeoffset NULL,
        CONSTRAINT [PK_Customers] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_Customers_Name] CHECK (LEN(LTRIM(RTRIM([Name]))) > 0),
        CONSTRAINT [FK_Customers_Users_CreatedById] FOREIGN KEY ([CreatedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    CREATE INDEX [IX_Sessions_SpecialCustomerId] ON [Sessions] ([SpecialCustomerId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    EXEC(N'ALTER TABLE [Sessions] ADD CONSTRAINT [CK_Sessions_Special_Beneficiary] CHECK ([UsesSpecialPrice] = 0 OR [SpecialCustomerId] IS NOT NULL)');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    EXEC(N'CREATE INDEX [IX_Sales_CustomerId] ON [Sales] ([CustomerId]) WHERE [CustomerId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    CREATE INDEX [IX_Customers_CreatedById] ON [Customers] ([CreatedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    CREATE UNIQUE INDEX [UX_Customers_NormalizedName] ON [Customers] ([NormalizedName]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [Sales] ADD CONSTRAINT [FK_Sales_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]) ON DELETE NO ACTION;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    ALTER TABLE [Sessions] ADD CONSTRAINT [FK_Sessions_Customers_SpecialCustomerId] FOREIGN KEY ([SpecialCustomerId]) REFERENCES [Customers] ([Id]) ON DELETE NO ACTION;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202115850_V2A_CustomersSpecialPrices'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261202115850_V2A_CustomersSpecialPrices', N'10.0.15');
END;

COMMIT;
GO

