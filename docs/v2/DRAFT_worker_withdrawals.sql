-- SUPERSEDED by EF migrations V2A/V2B (docs/v2/generated). DEFECTIVE: do not run. Known defect (customers draft): the backfill CTEs are syntactically broken (unclosed parenthesis, no alias, no FROM). The user has no real data, so no backfill is planned.
/*
  GHOST DRAFT MIGRATION #2 (worker withdrawals), FOR REVIEW ONLY. NOT EXECUTED. NOT RUN ON ANY DATABASE.
  Hand-written, never run on SQL Server. Separate from the customers/special-prices script so each can be approved on its own.
  Rules from the user (Dec 1, 15:22): staff records the withdrawal; it comes out of the shift drawer cash;
  the daily wage is recorded so ONLY the admin sees the balance (wage owed minus withdrawn).
  Design: a worker (name list, added once), a wage rate history, and withdrawals that point at the drawer movement
  (CashTransactions row) that reduces expected cash. The drawer movement itself is created by the app in the same
  transaction, using the existing withdrawal logic. The balance is computed, never stored.
*/
SET XACT_ABORT ON;
BEGIN TRAN;

IF OBJECT_ID(N'dbo.Workers') IS NULL
BEGIN
  CREATE TABLE dbo.Workers (
    Id             uniqueidentifier NOT NULL CONSTRAINT PK_Workers PRIMARY KEY,
    Name           nvarchar(100)    NOT NULL,
    NormalizedName nvarchar(100)    NOT NULL,
    IsActive       bit              NOT NULL CONSTRAINT DF_Workers_IsActive DEFAULT 1,
    CreatedById    uniqueidentifier NULL,
    LinkedUserId   uniqueidentifier NULL,  -- staff account of this person (cashier); NULL for a helper
    CreatedAt      datetimeoffset   NOT NULL,
    UpdatedAt      datetimeoffset   NULL,
    CONSTRAINT CK_Workers_Name CHECK (LEN(LTRIM(RTRIM(Name))) > 0),
    CONSTRAINT FK_Workers_Users_CreatedById FOREIGN KEY (CreatedById) REFERENCES dbo.Users(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_Workers_Users_LinkedUserId FOREIGN KEY (LinkedUserId) REFERENCES dbo.Users(Id) ON DELETE NO ACTION
  );
  CREATE UNIQUE INDEX UX_Workers_NormalizedName ON dbo.Workers(NormalizedName);
  CREATE UNIQUE INDEX UX_Workers_LinkedUserId ON dbo.Workers(LinkedUserId) WHERE LinkedUserId IS NOT NULL;
END;

/* Wage history: a wage change never rewrites the past. The admin sets it; staff never see this table. */
IF OBJECT_ID(N'dbo.WorkerWages') IS NULL
BEGIN
  CREATE TABLE dbo.WorkerWages (
    Id            uniqueidentifier NOT NULL CONSTRAINT PK_WorkerWages PRIMARY KEY,
    WorkerId      uniqueidentifier NOT NULL,
    DailyWage     decimal(18,2)    NOT NULL,
    EffectiveFrom date             NOT NULL,
    CreatedById   uniqueidentifier NOT NULL,
    CreatedAt     datetimeoffset   NOT NULL,
    CONSTRAINT CK_WorkerWages_Wage CHECK (DailyWage >= 0),
    CONSTRAINT FK_WorkerWages_Workers FOREIGN KEY (WorkerId) REFERENCES dbo.Workers(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_WorkerWages_Users FOREIGN KEY (CreatedById) REFERENCES dbo.Users(Id) ON DELETE NO ACTION
  );
  CREATE UNIQUE INDEX UX_WorkerWages_Worker_From ON dbo.WorkerWages(WorkerId, EffectiveFrom);
END;

/* Days worked per worker per month, entered by the admin. Earned = wage in force x days. */
IF OBJECT_ID(N'dbo.WorkerMonthDays') IS NULL
BEGIN
  CREATE TABLE dbo.WorkerMonthDays (
    Id          uniqueidentifier NOT NULL CONSTRAINT PK_WorkerMonthDays PRIMARY KEY,
    WorkerId    uniqueidentifier NOT NULL,
    [Month]     date             NOT NULL,          -- always the first day of the month
    DaysWorked  decimal(4,1)     NOT NULL,          -- half days allowed
    UpdatedById uniqueidentifier NOT NULL,
    CreatedAt   datetimeoffset   NOT NULL,
    UpdatedAt   datetimeoffset   NULL,
    CONSTRAINT CK_WorkerMonthDays_Days CHECK (DaysWorked >= 0 AND DaysWorked <= 31),
    CONSTRAINT FK_WorkerMonthDays_Workers FOREIGN KEY (WorkerId) REFERENCES dbo.Workers(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_WorkerMonthDays_Users FOREIGN KEY (UpdatedById) REFERENCES dbo.Users(Id) ON DELETE NO ACTION
  );
  CREATE UNIQUE INDEX UX_WorkerMonthDays_Worker_Month ON dbo.WorkerMonthDays(WorkerId, [Month]);
END;

/* Withdrawals: append only (no edit, no delete; a mistake is fixed by a reversal row, like other money here). */
IF OBJECT_ID(N'dbo.WorkerWithdrawals') IS NULL
BEGIN
  CREATE TABLE dbo.WorkerWithdrawals (
    Id                uniqueidentifier NOT NULL CONSTRAINT PK_WorkerWithdrawals PRIMARY KEY,
    WorkerId          uniqueidentifier NOT NULL,
    Amount            decimal(18,2)    NOT NULL,
    Note              nvarchar(300)    NULL,
    ShiftId           uniqueidentifier NOT NULL,
    CashTransactionId uniqueidentifier NOT NULL,       -- the drawer movement that lowers expected cash
    ReversalOfId      uniqueidentifier NULL,
    Reason            nvarchar(300)    NULL,                -- required on reversal rows (enforced by the app)
    IdempotencyKey    nvarchar(64)     NULL,
    CreatedById       uniqueidentifier NOT NULL,
    CreatedAt         datetimeoffset   NOT NULL,
    CONSTRAINT CK_WorkerWithdrawals_Amount CHECK (Amount > 0),
    CONSTRAINT FK_WorkerWithdrawals_Workers FOREIGN KEY (WorkerId) REFERENCES dbo.Workers(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_WorkerWithdrawals_Shifts FOREIGN KEY (ShiftId) REFERENCES dbo.Shifts(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_WorkerWithdrawals_Cash FOREIGN KEY (CashTransactionId) REFERENCES dbo.CashTransactions(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_WorkerWithdrawals_Reversal FOREIGN KEY (ReversalOfId) REFERENCES dbo.WorkerWithdrawals(Id) ON DELETE NO ACTION,
    CONSTRAINT FK_WorkerWithdrawals_Users FOREIGN KEY (CreatedById) REFERENCES dbo.Users(Id) ON DELETE NO ACTION
  );
  CREATE INDEX IX_WorkerWithdrawals_Worker_CreatedAt ON dbo.WorkerWithdrawals(WorkerId, CreatedAt);
  CREATE UNIQUE INDEX UX_WorkerWithdrawals_Cash ON dbo.WorkerWithdrawals(CashTransactionId);
  CREATE UNIQUE INDEX UX_WorkerWithdrawals_Key ON dbo.WorkerWithdrawals(CreatedById, IdempotencyKey) WHERE IdempotencyKey IS NOT NULL;
  CREATE UNIQUE INDEX UX_WorkerWithdrawals_Reversal ON dbo.WorkerWithdrawals(ReversalOfId) WHERE ReversalOfId IS NOT NULL;
END;

COMMIT;

/* ROLLBACK (drops the new data):
BEGIN TRAN; DROP TABLE dbo.WorkerWithdrawals; DROP TABLE dbo.WorkerMonthDays; DROP TABLE dbo.WorkerWages; DROP TABLE dbo.Workers; COMMIT;
*/
