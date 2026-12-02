using System.Globalization;
using System.Text.Json;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Vectors;

/// <summary>
/// Runs docs/v2/golden-vectors.json against the REAL backend code where the logic is reachable from the Domain project:
/// fold (NameNormalizer), drawer (Shift) and timezone (TimeZoneInfo on this machine).
/// specialPrice, debtAllocation, workerBalance and reversalRules live inside handlers and are NOT covered here (see tools/verify-vectors.mjs).
/// </summary>
public class VectorTests
{
    private static readonly JsonElement Root = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "golden-vectors.json"))).RootElement;

    private static decimal M(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    public static IEnumerable<object[]> FoldCases() =>
        Root.GetProperty("fold").EnumerateArray().Select((e, i) => new object[] { i, e.GetProperty("in").GetString()!, e.GetProperty("out").GetString()! });

    [Theory]
    [MemberData(nameof(FoldCases))]
    public void Fold_vector(int _, string input, string expected)
    {
        Assert.Equal(expected, NameNormalizer.Fold(input));
        // Folding twice must change nothing.
        Assert.Equal(expected, NameNormalizer.Fold(expected));
    }

    public static IEnumerable<object[]> InvalidCases() =>
        Root.GetProperty("foldInvalid").EnumerateArray().Select((e, i) => new object[] { i, e.GetString()! });

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public void FoldInvalid_vector_gives_empty_and_is_refused(int _, string input)
    {
        Assert.Equal(string.Empty, NameNormalizer.Fold(input));
        Assert.Throws<BusinessRuleValidationException>(() => Customer.Create(input, null, null));
        Assert.Throws<BusinessRuleValidationException>(() => Worker.Create(input, null));
    }

    public static IEnumerable<object[]> TimezoneCases() =>
        Root.GetProperty("timezone").EnumerateArray().Select((e, i) => new object[] { i, e.GetProperty("utc").GetString()!, e.GetProperty("cairoMonth").GetString()!, e.GetProperty("cairoLocal").GetString()! });

    [Theory]
    [MemberData(nameof(TimezoneCases))]
    public void Timezone_vector_Africa_Cairo(int _, string utc, string cairoMonth, string cairoLocal)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        var u = DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        var local = TimeZoneInfo.ConvertTime(u, tz);
        Assert.Equal(cairoMonth, local.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        var text = local.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + local.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "");
        Assert.Equal(cairoLocal, text);
    }

    private static Shift NewShift(decimal opening) =>
        new BusinessDay(new DateOnly(2026, 11, 21)).OpenShift(Guid.NewGuid(), opening);

    [Fact]
    public void Drawer_steps_expected_cash_after_each_step()
    {
        var steps = Root.GetProperty("drawer").GetProperty("steps").EnumerateArray().ToList();
        Shift? shift = null;
        var who = Guid.NewGuid();
        foreach (var s in steps)
        {
            var op = s.GetProperty("op").GetString()!;
            var amount = M(s.GetProperty("amount").GetString()!);
            var after = M(s.GetProperty("expectedAfter").GetString()!);
            if (op == "opening") shift = NewShift(amount);
            else
            {
                var type = op switch
                {
                    "saleCash" => CashTransactionType.SaleCash,
                    "debtPaymentCash" => CashTransactionType.DebtPayment,
                    "expense" => CashTransactionType.Expense,
                    "workerWithdrawal" => CashTransactionType.Withdrawal,
                    "workerWithdrawalReversal" => CashTransactionType.Adjustment, // no dedicated reversal type exists yet: closest existing type, direction is what matters
                    _ => throw new InvalidOperationException("unknown op " + op),
                };
                shift!.RecordCash(type, amount < 0 ? CashDirection.Out : CashDirection.In, Math.Abs(amount), who, "test");
            }
            Assert.Equal(after, shift!.ExpectedCash);
        }
    }

    public static IEnumerable<object[]> CloseCases() =>
        Root.GetProperty("drawer").GetProperty("closeRule").EnumerateArray().Select((e, i) => new object[] { i, e.GetProperty("expected").GetString()!, e.GetProperty("actual").GetString()!, e.GetProperty("difference").GetString()!, e.GetProperty("reasonRequired").GetBoolean() });

    [Theory]
    [MemberData(nameof(CloseCases))]
    public void Drawer_close_rule(int _, string expected, string actual, string difference, bool reasonRequired)
    {
        var shift = NewShift(M(expected));
        if (reasonRequired)
        {
            Assert.Throws<BusinessRuleValidationException>(() => shift.Close(M(actual), null));
            shift.Close(M(actual), "سبب");
        }
        else shift.Close(M(actual), null);
        Assert.Equal(M(difference), shift.CashDifference);
    }

    public static IEnumerable<object[]> LimitCases() =>
        Root.GetProperty("drawer").GetProperty("withdrawLimit").EnumerateArray().Select((e, i) => new object[] { i, e.GetProperty("drawerCash").GetString()!, e.GetProperty("amount").GetString()!, e.GetProperty("allowed").GetBoolean() });

    [Theory]
    [MemberData(nameof(LimitCases))]
    public void Drawer_withdraw_limit(int _, string drawerCash, string amount, bool allowed)
    {
        var a = M(amount);
        if (a == 0m) return; // vector says 0.00 is allowed; the user decided zero stays REFUSED. Covered by Zero_withdrawal_stays_refused.
        var shift = NewShift(M(drawerCash));
        if (allowed) shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, a, Guid.NewGuid(), "test");
        else
        {
            var ex = Assert.Throws<BusinessRuleValidationException>(() => shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, a, Guid.NewGuid(), "test"));
            Assert.DoesNotContain("1420", ex.Message); // staff must never learn the drawer amount
        }
    }

    [Fact]
    public void Zero_withdrawal_stays_refused()
    {
        var shift = NewShift(1420m);
        Assert.ThrowsAny<Exception>(() => shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 0m, Guid.NewGuid(), "test"));
    }

    private static readonly JsonElement Salary = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "golden-vectors-salary.json"))).RootElement;

    public static IEnumerable<object[]> SalaryCases() =>
        Salary.GetProperty("workerBalance").EnumerateArray().Select(e => new object[] { e.GetProperty("id").GetString()!, e.GetProperty("monthlySalary").ValueKind == JsonValueKind.Null ? "" : e.GetProperty("monthlySalary").GetString()!, e.GetProperty("openMinutes").GetInt32(), e.GetProperty("expect").GetProperty("hoursOpen").GetString()!, e.GetProperty("expect").GetProperty("shifts").GetString()!, e.GetProperty("expect").GetProperty("earned").GetString()! });

    [Theory]
    [MemberData(nameof(SalaryCases))]
    public void Salary_vector_hours_shifts_earned(string id, string salary, int minutes, string hours, string shifts, string earned)
    {
        // Real WorkerPay code. Withdrawals/month boundary part of these vectors is checked in tools/verify-vectors.mjs only.
        Assert.Equal(M(hours), WorkerPay.Hours(minutes));
        Assert.Equal(M(shifts), WorkerPay.Shifts(minutes));
        Assert.Equal(M(earned), WorkerPay.Earned(salary == "" ? 0m : M(salary), WorkerPay.Shifts(minutes)));
    }
}
