using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// The shift report is what the owner reconciles the drawer against, so its columns have to add up to the expected
/// cash: opening + cash sales + debt payments - expenses - withdrawals - stock purchases - refunds - supplier payments
/// - owner collections + adjustments. Two kinds of row were missing from it (an owner collection and an expense
/// reversal), so a shift with either could not be reconciled from the report at all.
///
/// Hand numbers: opening 1000, cash sale 60, a 40 drawer expense then its reversal, and a 300 owner collection.
/// Expected cash = 1000 + 60 - 40 + 40 - 300 = 760.
/// </summary>
public sealed class ShiftReportColumnsTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    [Fact]
    public async Task The_columns_rebuild_the_expected_cash_after_an_expense_reversal_and_an_owner_collection()
    {
        await using var db = NewDb();
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 1000m);
        // The expense row and the reversal row, so the cash movements below name the same entry the reversal cancels.
        var original = ExpenseEntry.Record("كهرباء", 40m, DateTimeOffset.UtcNow, MoneySource.Drawer, Admin, shift.Id);
        var expenseId = original.Id;

        shift.RecordCash(CashTransactionType.SaleCash, CashDirection.In, 60m, Staff, reason: "فاتورة");
        shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 40m, Staff, reason: "كهرباء", category: "كهرباء",
            sourceType: nameof(ExpenseEntry), sourceId: expenseId);
        shift.RecordCash(CashTransactionType.Adjustment, CashDirection.In, 40m, Admin, reason: "عكس مصروف", category: "كهرباء",
            sourceType: nameof(ExpenseEntry), sourceId: expenseId);
        shift.RecordCash(CashTransactionType.OwnerCollection, CashDirection.Out, 300m, Admin, reason: "تحصيل المالك");

        db.Shifts.Add(shift);
        // The reversal row is the authority for the netting: a reversal can land in a later shift than the expense it
        // cancels, so the report matches the pair by the expense id and not by both rows sitting in one shift.
        db.ExpenseEntries.Add(original);
        db.ExpenseEntries.Add(ExpenseEntry.Reverse(original, Admin, "عكس مصروف", cashTransactionId: null));
        await db.SaveChangesAsync();

        var rows = await new ReportQueries(db).GetShiftReportAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var row = Assert.Single(rows);

        Assert.Equal(760m, row.ExpectedCash);
        // The expense is netted against the reversal that cancels it, as the dashboard's expense figure does.
        Assert.Equal(0m, row.Expenses);
        // The reversal is not counted a second time among the adjustments.
        Assert.Equal(0m, row.Adjustments);
        Assert.Equal(300m, row.OwnerCollections);

        var columns = row.OpeningCash + row.SalesCash + row.DebtPayments - row.Expenses - row.Withdrawals
                      - row.StockPurchases - row.Refunds - row.SupplierPayments - row.OwnerCollections + row.Adjustments;
        Assert.Equal(row.ExpectedCash, columns);
    }

    [Fact]
    public async Task An_adjustment_that_is_not_an_expense_reversal_stays_in_its_own_column()
    {
        await using var db = NewDb();
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 1000m);

        // A supplier payment taken back into the drawer: an Adjustment-In that names no expense.
        shift.RecordCash(CashTransactionType.Adjustment, CashDirection.In, 25m, Admin, reason: "عكس دفعة مورد",
            sourceType: nameof(SupplierPayment), sourceId: Guid.NewGuid());

        db.Shifts.Add(shift);
        await db.SaveChangesAsync();

        var rows = await new ReportQueries(db).GetShiftReportAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var row = Assert.Single(rows);

        Assert.Equal(0m, row.Expenses);
        Assert.Equal(25m, row.Adjustments);
        Assert.Equal(1025m, row.ExpectedCash);
        Assert.Equal(row.ExpectedCash, row.OpeningCash + row.Adjustments);
    }

    /// <summary>
    /// Repaying the admin out of the drawer (design 3, 11 Dec 2026) takes cash out like any other settlement, so the
    /// report has to account for it: without it the columns would show 300 more than the drawer actually holds.
    /// Hand numbers: opening 1000, a cash sale of 60, and 300 paid back to the admin = 760 expected.
    /// </summary>
    [Fact]
    public async Task A_repayment_to_the_admin_rebuilds_the_expected_cash()
    {
        await using var db = NewDb();
        var shift = new BusinessDay(new DateOnly(2026, 12, 11)).OpenShift(Staff, 1000m);

        shift.RecordCash(CashTransactionType.SaleCash, CashDirection.In, 60m, Staff, reason: "فاتورة");
        shift.RecordCash(CashTransactionType.AdminPayableRepayment, CashDirection.Out, 300m, Admin,
            reason: "ردّ مستحق: إيجار", category: "مستحقات الأدمن", beneficiaryUserId: Admin,
            sourceType: nameof(AdminPayable), sourceId: Guid.NewGuid());

        db.Shifts.Add(shift);
        await db.SaveChangesAsync();

        var rows = await new ReportQueries(db).GetShiftReportAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var row = Assert.Single(rows);

        Assert.Equal(760m, row.ExpectedCash);
        Assert.Equal(-300m, row.Adjustments);
        var columns = row.OpeningCash + row.SalesCash + row.DebtPayments - row.Expenses - row.Withdrawals
                      - row.StockPurchases - row.Refunds - row.SupplierPayments - row.OwnerCollections + row.Adjustments;
        Assert.Equal(row.ExpectedCash, columns);
    }
}
