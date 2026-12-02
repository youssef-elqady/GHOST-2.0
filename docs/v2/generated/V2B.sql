BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE TABLE [Workers] (
        [Id] uniqueidentifier NOT NULL,
        [Name] nvarchar(100) NOT NULL,
        [NormalizedName] nvarchar(100) NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedById] uniqueidentifier NULL,
        [LinkedUserId] uniqueidentifier NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [UpdatedAt] datetimeoffset NULL,
        CONSTRAINT [PK_Workers] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_Workers_Name] CHECK (LEN(LTRIM(RTRIM([Name]))) > 0),
        CONSTRAINT [FK_Workers_Users_CreatedById] FOREIGN KEY ([CreatedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_Workers_Users_LinkedUserId] FOREIGN KEY ([LinkedUserId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE TABLE [WorkerMonthDays] (
        [Id] uniqueidentifier NOT NULL,
        [WorkerId] uniqueidentifier NOT NULL,
        [Month] date NOT NULL,
        [DaysWorked] decimal(4,1) NOT NULL,
        [UpdatedById] uniqueidentifier NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [UpdatedAt] datetimeoffset NULL,
        CONSTRAINT [PK_WorkerMonthDays] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_WorkerMonthDays_Days] CHECK ([DaysWorked] >= 0 AND [DaysWorked] <= 31),
        CONSTRAINT [FK_WorkerMonthDays_Users_UpdatedById] FOREIGN KEY ([UpdatedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_WorkerMonthDays_Workers_WorkerId] FOREIGN KEY ([WorkerId]) REFERENCES [Workers] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE TABLE [WorkerWages] (
        [Id] uniqueidentifier NOT NULL,
        [WorkerId] uniqueidentifier NOT NULL,
        [MonthlySalary] decimal(18,2) NOT NULL,
        [EffectiveFrom] date NOT NULL,
        [CreatedById] uniqueidentifier NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [UpdatedAt] datetimeoffset NULL,
        CONSTRAINT [PK_WorkerWages] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_WorkerWages_Wage] CHECK ([MonthlySalary] >= 0),
        CONSTRAINT [FK_WorkerWages_Users_CreatedById] FOREIGN KEY ([CreatedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_WorkerWages_Workers_WorkerId] FOREIGN KEY ([WorkerId]) REFERENCES [Workers] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE TABLE [WorkerWithdrawals] (
        [Id] uniqueidentifier NOT NULL,
        [WorkerId] uniqueidentifier NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [Note] nvarchar(300) NULL,
        [ShiftId] uniqueidentifier NOT NULL,
        [CashTransactionId] uniqueidentifier NOT NULL,
        [ReversalOfId] uniqueidentifier NULL,
        [Reason] nvarchar(300) NULL,
        [IdempotencyKey] nvarchar(64) NULL,
        [CreatedById] uniqueidentifier NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [UpdatedAt] datetimeoffset NULL,
        CONSTRAINT [PK_WorkerWithdrawals] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_WorkerWithdrawals_Amount] CHECK ([Amount] > 0),
        CONSTRAINT [FK_WorkerWithdrawals_CashTransactions_CashTransactionId] FOREIGN KEY ([CashTransactionId]) REFERENCES [CashTransactions] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_WorkerWithdrawals_Shifts_ShiftId] FOREIGN KEY ([ShiftId]) REFERENCES [Shifts] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_WorkerWithdrawals_Users_CreatedById] FOREIGN KEY ([CreatedById]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_WorkerWithdrawals_WorkerWithdrawals_ReversalOfId] FOREIGN KEY ([ReversalOfId]) REFERENCES [WorkerWithdrawals] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_WorkerWithdrawals_Workers_WorkerId] FOREIGN KEY ([WorkerId]) REFERENCES [Workers] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE INDEX [IX_WorkerMonthDays_UpdatedById] ON [WorkerMonthDays] ([UpdatedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE UNIQUE INDEX [UX_WorkerMonthDays_Worker_Month] ON [WorkerMonthDays] ([WorkerId], [Month]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE INDEX [IX_Workers_CreatedById] ON [Workers] ([CreatedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_Workers_LinkedUserId] ON [Workers] ([LinkedUserId]) WHERE [LinkedUserId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE UNIQUE INDEX [UX_Workers_NormalizedName] ON [Workers] ([NormalizedName]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE INDEX [IX_WorkerWages_CreatedById] ON [WorkerWages] ([CreatedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE UNIQUE INDEX [UX_WorkerWages_Worker_From] ON [WorkerWages] ([WorkerId], [EffectiveFrom]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE INDEX [IX_WorkerWithdrawals_ShiftId] ON [WorkerWithdrawals] ([ShiftId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE INDEX [IX_WorkerWithdrawals_Worker_CreatedAt] ON [WorkerWithdrawals] ([WorkerId], [CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    CREATE UNIQUE INDEX [UX_WorkerWithdrawals_Cash] ON [WorkerWithdrawals] ([CashTransactionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_WorkerWithdrawals_Key] ON [WorkerWithdrawals] ([CreatedById], [IdempotencyKey]) WHERE [IdempotencyKey] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_WorkerWithdrawals_Reversal] ON [WorkerWithdrawals] ([ReversalOfId]) WHERE [ReversalOfId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261202120444_V2B_WorkerWithdrawals'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261202120444_V2B_WorkerWithdrawals', N'10.0.15');
END;

COMMIT;
GO

