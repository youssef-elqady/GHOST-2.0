-- V2N: ingredients are measured in their own base unit (owner's ruling, 3 Dec 2026 22:46).
-- Safe to run once. Nullable, so existing products and ingredients keep working unchanged.
IF COL_LENGTH('dbo.Products', 'UnitKind') IS NULL
BEGIN
    ALTER TABLE dbo.Products ADD UnitKind nvarchar(20) NULL;
END
GO
