using GHOST.Application.Reads;

namespace GHOST.Tests.Operations;

/// <summary>
/// The pure part of the attendance screen: how an audit action becomes a timeline kind, and how the
/// amount, invoice number and reason are read from the JSON already stored on the audit row.
/// </summary>
public sealed class AttendanceKindTests
{
    [Theory]
    [InlineData("Authentication.LoginSucceeded", AttendanceKinds.Login)]
    [InlineData("Authentication.Logout", AttendanceKinds.Logout)]
    [InlineData("Shift.Opened", AttendanceKinds.ShiftOpen)]
    [InlineData("Shift.Closed", AttendanceKinds.ShiftClose)]
    [InlineData("Sale.Paid", AttendanceKinds.SalePaid)]
    [InlineData("Sale.PaidWithDiscount", AttendanceKinds.SalePaid)]
    [InlineData("Sale.Refunded", AttendanceKinds.SaleRefund)]
    [InlineData("Sale.Printed", AttendanceKinds.SalePrint)]
    [InlineData("Sale.Reprinted", AttendanceKinds.SalePrint)]
    [InlineData("Setting.Changed", AttendanceKinds.OtherChange)]
    [InlineData("Product.PriceChanged", AttendanceKinds.OtherChange)]
    public void Every_action_gets_the_kind_the_screen_shows(string action, string expected) =>
        Assert.Equal(expected, AttendanceKinds.Of(action));

    [Fact]
    public void A_login_that_failed_is_not_attendance()
    {
        // Only a successful login is a staff arrival. Failed attempts stay in the audit trail as other changes.
        Assert.Equal(AttendanceKinds.OtherChange, AttendanceKinds.Of("Authentication.LoginFailed"));
        Assert.DoesNotContain("Authentication.LoginFailed", AttendanceKinds.TrackedActions);
    }

    [Theory]
    [InlineData(null, AttendanceKinds.All)]
    [InlineData("", AttendanceKinds.All)]
    [InlineData("  ", AttendanceKinds.All)]
    [InlineData("auth", AttendanceKinds.Auth)]
    [InlineData("SHIFT", AttendanceKinds.Shift)]
    [InlineData(" Sale ", AttendanceKinds.Sale)]
    [InlineData("change", AttendanceKinds.Change)]
    public void The_kind_filter_accepts_the_reviewed_names(string? value, string expected)
    {
        Assert.True(AttendanceKinds.TryParse(value, out var kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("everything")]
    [InlineData("logins")]
    public void An_unknown_kind_filter_is_refused(string value) =>
        Assert.False(AttendanceKinds.TryParse(value, out _));

    [Fact]
    public void The_three_groups_do_not_overlap()
    {
        var tracked = AttendanceKinds.TrackedActions.ToList();

        Assert.Equal(tracked.Count, tracked.Distinct().Count());
        Assert.Equal(
            tracked.Count,
            AttendanceKinds.AuthActions.Length + AttendanceKinds.ShiftActions.Length + AttendanceKinds.SaleActions.Length);
    }

    [Fact]
    public void A_sale_row_gives_its_total_and_invoice_number()
    {
        var details = AttendanceEventDetails.FromJson(
            """{"InvoiceNumber":"INV-000123","Subtotal":90,"DiscountAmount":10,"Total":80,"DiscountReason":null}""");

        Assert.Equal(80m, details.Amount);
        Assert.Equal("INV-000123", details.InvoiceNumber);
        Assert.Null(details.Note);
    }

    [Fact]
    public void A_shift_close_row_gives_its_difference_and_reason()
    {
        var details = AttendanceEventDetails.FromJson(
            """{"BusinessDayId":"x","expectedCash":500,"actualCash":480,"difference":-20,"reason":"نقص في الدرج"}""");

        Assert.Equal(-20m, details.Amount);
        Assert.Equal("نقص في الدرج", details.Note);
        Assert.Null(details.InvoiceNumber);
    }

    [Fact]
    public void A_shift_open_row_gives_its_opening_cash()
    {
        var details = AttendanceEventDetails.FromJson("""{"businessDayId":"x","staffUserId":"y","openingCash":300}""");

        Assert.Equal(300m, details.Amount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"total":"eighty"}""")]
    public void An_unreadable_row_is_shown_without_details(string? newValues)
    {
        var details = AttendanceEventDetails.FromJson(newValues);

        Assert.Null(details.Amount);
        Assert.Null(details.InvoiceNumber);
        Assert.Null(details.Note);
    }
}
