-- V2O: the admin-defined withdrawal labels (owner, 3 Dec 2026 22:32).
-- Safe to run once. Nothing existing is changed or dropped; this only adds a table.
IF OBJECT_ID(N'dbo.WithdrawalCategories', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.WithdrawalCategories
    (
        Id          uniqueidentifier NOT NULL CONSTRAINT PK_WithdrawalCategories PRIMARY KEY,
        Name        nvarchar(50)     NOT NULL,
        IsActive    bit              NOT NULL CONSTRAINT DF_WithdrawalCategories_IsActive DEFAULT (1),
        CreatedById uniqueidentifier NOT NULL,
        CreatedAt   datetimeoffset   NOT NULL,
        CONSTRAINT FK_WithdrawalCategories_AspNetUsers_CreatedById
            FOREIGN KEY (CreatedById) REFERENCES dbo.AspNetUsers (Id)
    );

    CREATE UNIQUE INDEX UX_WithdrawalCategories_Name ON dbo.WithdrawalCategories (Name);
    CREATE INDEX IX_WithdrawalCategories_CreatedById ON dbo.WithdrawalCategories (CreatedById);
END
GO
