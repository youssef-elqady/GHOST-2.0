BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    ALTER TABLE [StockMovements] DROP CONSTRAINT [CK_StockMovements_BalanceAfter];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    ALTER TABLE [Products] DROP CONSTRAINT [CK_Products_StockQuantity];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    ALTER TABLE [Products] ADD [IsIngredient] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    CREATE TABLE [ProductCategories] (
        [Id] uniqueidentifier NOT NULL,
        [Name] nvarchar(100) NOT NULL,
        [NormalizedName] nvarchar(100) NOT NULL,
        [IconKey] nvarchar(30) NOT NULL,
        [SortOrder] int NOT NULL,
        [IsHidden] bit NOT NULL,
        [BuiltInKey] nvarchar(20) NULL,
        [CreatedAt] datetimeoffset(7) NOT NULL,
        [UpdatedAt] datetimeoffset(7) NULL,
        CONSTRAINT [PK_ProductCategories] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_ProductCategories_Name] CHECK (LEN(LTRIM(RTRIM([Name]))) > 0)
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    CREATE TABLE [RecipeLines] (
        [Id] uniqueidentifier NOT NULL,
        [ProductId] uniqueidentifier NOT NULL,
        [IngredientId] uniqueidentifier NOT NULL,
        [Quantity] decimal(18,3) NOT NULL,
        [CreatedAt] datetimeoffset(7) NOT NULL,
        [UpdatedAt] datetimeoffset(7) NULL,
        CONSTRAINT [PK_RecipeLines] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_RecipeLines_Quantity] CHECK ([Quantity] > 0),
        CONSTRAINT [FK_RecipeLines_Products_IngredientId] FOREIGN KEY ([IngredientId]) REFERENCES [Products] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_RecipeLines_Products_ProductId] FOREIGN KEY ([ProductId]) REFERENCES [Products] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    IF EXISTS (SELECT * FROM [sys].[identity_columns] WHERE [name] IN (N'Id', N'BuiltInKey', N'CreatedAt', N'IconKey', N'IsHidden', N'Name', N'NormalizedName', N'SortOrder', N'UpdatedAt') AND [object_id] = OBJECT_ID(N'[ProductCategories]'))
        SET IDENTITY_INSERT [ProductCategories] ON;
    EXEC(N'INSERT INTO [ProductCategories] ([Id], [BuiltInKey], [CreatedAt], [IconKey], [IsHidden], [Name], [NormalizedName], [SortOrder], [UpdatedAt])
    VALUES (''1230db8d-3435-516d-84dc-1a29c43ebf36'', N''extras'', ''2026-12-02T00:00:00.0000000+00:00'', N''plus'', CAST(0 AS bit), N''إضافات'', N''اضافات'', 10, NULL),
    (''2352130f-62a5-57a2-bd47-bc20c3d992a2'', N''shake'', ''2026-12-02T00:00:00.0000000+00:00'', N''ice-cream'', CAST(0 AS bit), N''ميلك شيك'', N''ميلك شيك'', 4, NULL),
    (''60c7c767-1999-5db7-b9d9-67116d369387'', N''sweets'', ''2026-12-02T00:00:00.0000000+00:00'', N''cake'', CAST(0 AS bit), N''حلويات'', N''حلويات'', 8, NULL),
    (''69e7dea3-fc5f-55a4-bbe0-0cfdfa279276'', N''ready'', ''2026-12-02T00:00:00.0000000+00:00'', N''cup-soda'', CAST(0 AS bit), N''مشروبات جاهزة'', N''مشروبات جاهزه'', 7, NULL),
    (''6e7cb8ec-7a95-5810-8806-cc9d8e278a1e'', N''cold'', ''2026-12-02T00:00:00.0000000+00:00'', N''snowflake'', CAST(0 AS bit), N''مشروبات باردة'', N''مشروبات بارده'', 5, NULL),
    (''779d9397-945a-5e0b-9650-8a2128bb3d57'', N''smoothie'', ''2026-12-02T00:00:00.0000000+00:00'', N''blend'', CAST(0 AS bit), N''سموزي'', N''سموزي'', 2, NULL),
    (''97a6c651-2c91-5a0f-90ef-5d81f45f2ecd'', N''hot'', ''2026-12-02T00:00:00.0000000+00:00'', N''coffee'', CAST(0 AS bit), N''مشروبات ساخنة'', N''مشروبات ساخنه'', 6, NULL),
    (''9af60638-3be9-55ca-9522-1b19f93c70b7'', N''snacks'', ''2026-12-02T00:00:00.0000000+00:00'', N''cookie'', CAST(0 AS bit), N''سناكس'', N''سناكس'', 9, NULL),
    (''9d154c2a-9f78-5a9f-b1a6-4355ee832857'', N''mojito'', ''2026-12-02T00:00:00.0000000+00:00'', N''martini'', CAST(0 AS bit), N''موهيتو'', N''موهيتو'', 3, NULL),
    (''c4d298bf-a1ca-5188-83db-2f1466ffac39'', N''fresh'', ''2026-12-02T00:00:00.0000000+00:00'', N''citrus'', CAST(0 AS bit), N''فريش'', N''فريش'', 1, NULL)');
    IF EXISTS (SELECT * FROM [sys].[identity_columns] WHERE [name] IN (N'Id', N'BuiltInKey', N'CreatedAt', N'IconKey', N'IsHidden', N'Name', N'NormalizedName', N'SortOrder', N'UpdatedAt') AND [object_id] = OBJECT_ID(N'[ProductCategories]'))
        SET IDENTITY_INSERT [ProductCategories] OFF;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    EXEC(N'ALTER TABLE [StockMovements] ADD CONSTRAINT [CK_StockMovements_BalanceAfter] CHECK ([BalanceAfter] >= 0 OR [Type] = 6)');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    EXEC(N'ALTER TABLE [Products] ADD CONSTRAINT [CK_Products_StockQuantity] CHECK ([StockQuantity] >= 0 OR [IsIngredient] = 1)');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_ProductCategories_BuiltInKey] ON [ProductCategories] ([BuiltInKey]) WHERE [BuiltInKey] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    CREATE UNIQUE INDEX [UX_ProductCategories_NormalizedName] ON [ProductCategories] ([NormalizedName]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    CREATE INDEX [IX_RecipeLines_IngredientId] ON [RecipeLines] ([IngredientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    CREATE UNIQUE INDEX [UX_RecipeLines_Product_Ingredient] ON [RecipeLines] ([ProductId], [IngredientId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202141850_V2C_CategoriesRecipesIngredients'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261202141850_V2C_CategoriesRecipesIngredients', N'10.0.15');
END;

COMMIT;
GO

