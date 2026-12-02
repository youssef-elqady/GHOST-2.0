-- SUPERSEDED by EF migrations V2A/V2B (docs/v2/generated). DEFECTIVE: do not run. Known defect (customers draft): the backfill CTEs are syntactically broken (unclosed parenthesis, no alias, no FROM). The user has no real data, so no backfill is planned.
/*
  GHOST DRAFT MIGRATION, FOR REVIEW ONLY. NOT EXECUTED. NOT RUN ON ANY DATABASE.
  Written by hand against the entity configurations in the repo (table names and types copied from the
  existing migrations). It has never been run on SQL Server and is not an EF migration yet.
  Scope: customers (debts accumulate per person) + special price list. The cleaner-withdrawals table is NOT here
  (waiting for his answers). Apply only on a scratch DB first, after a backup.
  Everything is one transaction: any error rolls back all of it. Re-running is safe (IF NOT EXISTS guards).
*/
SET XACT_ABORT ON;
BEGIN TRAN;

/* 1. Customers. One row per person. Name uniqueness is case-insensitive under the DB collation. */
IF OBJECT_ID(N'dbo.Customers') IS NULL
BEGIN
  CREATE TABLE dbo.Customers (
    Id            uniqueidentifier NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
    Name          nvarchar(100)    NOT NULL,
    NormalizedName nvarchar(100)   NOT NULL,   -- trimmed, single spaces; the app also folds Arabic letter variants
    Phone         nvarchar(30)     NULL,
    IsActive      bit              NOT NULL CONSTRAINT DF_Customers_IsActive DEFAULT 1,
    CreatedById   uniqueidentifier NULL,
    CreatedAt     datetimeoffset   NOT NULL,
    UpdatedAt     datetimeoffset   NULL,
    CONSTRAINT CK_Customers_Name CHECK (LEN(LTRIM(RTRIM(Name))) > 0),
    CONSTRAINT FK_Customers_Users_CreatedById FOREIGN KEY (CreatedById) REFERENCES dbo.Users(Id) ON DELETE NO ACTION
  );
  CREATE UNIQUE INDEX UX_Customers_NormalizedName ON dbo.Customers(NormalizedName);
END;

/* 2. Sales: link to a customer, and special price fields. Existing rows keep working: all new columns are nullable or defaulted. */
IF COL_LENGTH('dbo.Sales','CustomerId') IS NULL
  ALTER TABLE dbo.Sales ADD CustomerId uniqueidentifier NULL
    CONSTRAINT FK_Sales_Customers_CustomerId FOREIGN KEY REFERENCES dbo.Customers(Id) ON DELETE NO ACTION;
IF COL_LENGTH('dbo.Sales','IsSpecialPrice') IS NULL
  ALTER TABLE dbo.Sales ADD IsSpecialPrice bit NOT NULL CONSTRAINT DF_Sales_IsSpecialPrice DEFAULT 0;
IF COL_LENGTH('dbo.Sales','SpecialPriceDifference') IS NULL
  ALTER TABLE dbo.Sales ADD SpecialPriceDifference decimal(18,2) NOT NULL CONSTRAINT DF_Sales_SpecialPriceDiff DEFAULT 0;
EXEC(N'IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = ''IX_Sales_CustomerId'') CREATE INDEX IX_Sales_CustomerId ON dbo.Sales(CustomerId) WHERE CustomerId IS NOT NULL;');
EXEC(N'IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = ''IX_Sales_IsSpecialPrice_CreatedAt'') CREATE INDEX IX_Sales_IsSpecialPrice_CreatedAt ON dbo.Sales(CreatedAt) WHERE IsSpecialPrice = 1;');
/* A special price sale must name its beneficiary. Enforced here as well as in the app. */
EXEC(N'IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = ''CK_Sales_SpecialPrice_Beneficiary'')
  ALTER TABLE dbo.Sales ADD CONSTRAINT CK_Sales_SpecialPrice_Beneficiary CHECK (IsSpecialPrice = 0 OR CustomerId IS NOT NULL);');
EXEC(N'IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = ''CK_Sales_SpecialPriceDifference'')
  ALTER TABLE dbo.Sales ADD CONSTRAINT CK_Sales_SpecialPriceDifference CHECK (SpecialPriceDifference >= 0);');

/* 3. SaleItems: remember the normal price at sale time next to the applied price (UnitPrice already holds what was charged). */
IF COL_LENGTH('dbo.SaleItems','NormalUnitPrice') IS NULL
  ALTER TABLE dbo.SaleItems ADD NormalUnitPrice decimal(18,2) NULL;   -- NULL on every old row and on normal-price sales

/* 4. Special price list, products: NULL = not on the list. A price is set only by the admin. */
IF COL_LENGTH('dbo.Products','SpecialPrice') IS NULL
  ALTER TABLE dbo.Products ADD SpecialPrice decimal(18,2) NULL;
EXEC(N'IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = ''CK_Products_SpecialPrice'')
  ALTER TABLE dbo.Products ADD CONSTRAINT CK_Products_SpecialPrice CHECK (SpecialPrice IS NULL OR SpecialPrice >= 0);');

/* 5. Special price list, devices: one optional special hourly rate per device and play type (next to HourlyRate). */
IF COL_LENGTH('dbo.DeviceRates','SpecialHourlyRate') IS NULL
  ALTER TABLE dbo.DeviceRates ADD SpecialHourlyRate decimal(18,2) NULL;
EXEC(N'IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = ''CK_DeviceRates_SpecialHourlyRate'')
  ALTER TABLE dbo.DeviceRates ADD CONSTRAINT CK_DeviceRates_SpecialHourlyRate CHECK (SpecialHourlyRate IS NULL OR SpecialHourlyRate >= 0);');

/* 6. Sessions: the special rate is decided at session start only and never changes afterwards. */
IF COL_LENGTH('dbo.Sessions','UsesSpecialPrice') IS NULL
  ALTER TABLE dbo.Sessions ADD UsesSpecialPrice bit NOT NULL CONSTRAINT DF_Sessions_UsesSpecialPrice DEFAULT 0;
IF COL_LENGTH('dbo.Sessions','SpecialCustomerId') IS NULL
  ALTER TABLE dbo.Sessions ADD SpecialCustomerId uniqueidentifier NULL
    CONSTRAINT FK_Sessions_Customers_SpecialCustomerId FOREIGN KEY REFERENCES dbo.Customers(Id) ON DELETE NO ACTION;
EXEC(N'IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = ''CK_Sessions_Special_Beneficiary'')
  ALTER TABLE dbo.Sessions ADD CONSTRAINT CK_Sessions_Special_Beneficiary CHECK (UsesSpecialPrice = 0 OR SpecialCustomerId IS NOT NULL);');
/* SessionSegments.AppliedHourlyRate already freezes the rate used per segment, so billing and shift totals keep working unchanged. */

/* 7. Backfill: turn existing debt names into customers so old debts group under one person.
   The folded key must match the app's NameNormalizer.Fold: alef variants -> ا, ى -> ي, ة -> ه, diacritics/tatweel dropped, lower case, single spaces.
   (Runs of 3+ spaces inside a name are not collapsed here; the app collapses them. Check with the query below.)
   CONSEQUENCE: old names that differ only by those letter variants become ONE customer (the unique index requires it).
   Inspect first (read only):
     SELECT DebtCustomerName, COUNT(*) FROM dbo.Sales WHERE DebtCustomerName IS NOT NULL GROUP BY DebtCustomerName ORDER BY 1; */
;WITH Src AS (
  SELECT LTRIM(RTRIM(s.DebtCustomerName)) AS Display,
         LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(s.DebtCustomerName)), N'أ', N'ا'), N'إ', N'ا'), N'آ', N'ا'), N'ٱ', N'ا'), N'ى', N'ي'), N'ة', N'ه'), N'ـ', N''), NCHAR(1611), N''), NCHAR(1612), N''), NCHAR(1613), N''), NCHAR(1614), N''), NCHAR(1615), N''), NCHAR(1616), N''), NCHAR(1617), N''), NCHAR(1618), N''), N'  ', N' '), N'  ', N' '))
INSERT INTO dbo.Customers (Id, Name, NormalizedName, IsActive, CreatedAt)
SELECT NEWID(), MIN(Display), Folded, 1, SYSDATETIMEOFFSET()
FROM Src
WHERE NOT EXISTS (SELECT 1 FROM dbo.Customers c WHERE c.NormalizedName = Src.Folded)
GROUP BY Folded;

;WITH Keyed AS (
  SELECT s.Id AS SaleId,
         LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(s.DebtCustomerName)), N'أ', N'ا'), N'إ', N'ا'), N'آ', N'ا'), N'ٱ', N'ا'), N'ى', N'ي'), N'ة', N'ه'), N'ـ', N''), NCHAR(1611), N''), NCHAR(1612), N''), NCHAR(1613), N''), NCHAR(1614), N''), NCHAR(1615), N''), NCHAR(1616), N''), NCHAR(1617), N''), NCHAR(1618), N''), N'  ', N' '), N'  ', N' '))
UPDATE s SET s.CustomerId = c.Id
FROM dbo.Sales s JOIN Keyed k ON k.SaleId = s.Id JOIN dbo.Customers c ON c.NormalizedName = k.Folded;
/* DebtCustomerName is kept as is (history and rollback). */

COMMIT;

/* VERIFY after applying (read only):
   SELECT COUNT(*) FROM dbo.Customers;
   SELECT COUNT(*) FROM dbo.Sales WHERE DebtCustomerName IS NOT NULL AND CustomerId IS NULL;   -- expect 0
   SELECT COUNT(*) FROM dbo.Sales WHERE IsSpecialPrice = 1;                                      -- expect 0 right after
*/

/* ROLLBACK SCRIPT (run only if you must undo; it drops the new data):
BEGIN TRAN;
ALTER TABLE dbo.Sessions DROP CONSTRAINT CK_Sessions_Special_Beneficiary, FK_Sessions_Customers_SpecialCustomerId, DF_Sessions_UsesSpecialPrice;
ALTER TABLE dbo.Sessions DROP COLUMN SpecialCustomerId, UsesSpecialPrice;
ALTER TABLE dbo.DeviceRates DROP CONSTRAINT CK_DeviceRates_SpecialHourlyRate; ALTER TABLE dbo.DeviceRates DROP COLUMN SpecialHourlyRate;
ALTER TABLE dbo.Products DROP CONSTRAINT CK_Products_SpecialPrice; ALTER TABLE dbo.Products DROP COLUMN SpecialPrice;
ALTER TABLE dbo.SaleItems DROP COLUMN NormalUnitPrice;
DROP INDEX IX_Sales_CustomerId ON dbo.Sales; DROP INDEX IX_Sales_IsSpecialPrice_CreatedAt ON dbo.Sales;
ALTER TABLE dbo.Sales DROP CONSTRAINT CK_Sales_SpecialPrice_Beneficiary, CK_Sales_SpecialPriceDifference, FK_Sales_Customers_CustomerId, DF_Sales_IsSpecialPrice, DF_Sales_SpecialPriceDiff;
ALTER TABLE dbo.Sales DROP COLUMN CustomerId, IsSpecialPrice, SpecialPriceDifference;
DROP TABLE dbo.Customers;
COMMIT;
*/
