using System.Text.Json;
using GHOST.Domain.Enums;

namespace GHOST.Application.Reads;

/// <summary>
/// One audit row shaped for the attendance screen. Nothing here is computed from money rules:
/// amounts and invoice numbers are the ones already recorded on the audit row when the operation happened.
/// </summary>
public sealed record AttendanceEventDto(
    Guid Id,
    DateTimeOffset At,
    Guid? UserId,
    string? UserName,
    string ActorType,
    string Action,
    string Kind,
    string EntityType,
    string? EntityId,
    decimal? Amount,
    string? InvoiceNumber,
    string? Note);

/// <summary>Per staff member totals for one range: what they logged in/out, opened/closed and billed.</summary>
public sealed record StaffAttendanceRow(
    Guid UserId,
    string? UserName,
    int Logins,
    DateTimeOffset? FirstLoginAt,
    DateTimeOffset? LastLogoutAt,
    int ShiftsOpened,
    int ShiftsClosed,
    int Invoices,
    decimal SalesTotal,
    int Refunds,
    decimal RefundsTotal,
    decimal CashDifference);

/// <summary>Per shift totals for one range: who opened it, when, and what was billed on it.</summary>
public sealed record ShiftAttendanceRow(
    Guid ShiftId,
    Guid BusinessDayId,
    Guid StaffUserId,
    string? StaffName,
    ShiftStatus Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt,
    decimal OpeningCash,
    decimal? ActualCash,
    decimal? CashDifference,
    int Invoices,
    decimal SalesTotal);

/// <summary>Half-open range [From, To). Kind is null for every event, or one of <see cref="AttendanceKinds"/>.</summary>
public sealed record AttendanceFilter(DateTimeOffset From, DateTimeOffset To, Guid? StaffUserId, string? Kind);

/// <summary>Which audit events count as attendance, and how each one is labelled.</summary>
public static class AttendanceKinds
{
    public const string All = "all";
    public const string Auth = "auth";
    public const string Shift = "shift";
    public const string Sale = "sale";
    public const string Change = "change";

    public const string Login = "login";
    public const string Logout = "logout";
    public const string ShiftOpen = "shift-open";
    public const string ShiftClose = "shift-close";
    public const string SalePaid = "sale";
    public const string SaleRefund = "refund";
    public const string SalePrint = "print";
    public const string OtherChange = "change";

    public const string LoginAction = "Authentication.LoginSucceeded";
    public const string LogoutAction = "Authentication.Logout";
    public const string ShiftOpenAction = "Shift.Opened";
    public const string ShiftCloseAction = "Shift.Closed";

    public static readonly string[] AuthActions = [LoginAction, LogoutAction];

    public static readonly string[] ShiftActions = [ShiftOpenAction, ShiftCloseAction];

    public static readonly string[] SaleActions =
    [
        "Sale.Paid", "Sale.PaidWithDiscount", "Sale.Refunded", "Sale.Printed", "Sale.Reprinted"
    ];

    /// <summary>Everything the attendance screen classifies. The "change" filter is every audit row outside this set.</summary>
    public static readonly string[] TrackedActions = [.. AuthActions, .. ShiftActions, .. SaleActions];

    /// <summary>Accepts an empty/null value as "all". Returns false for an unknown filter.</summary>
    public static bool TryParse(string? value, out string kind)
    {
        kind = All;
        if (string.IsNullOrWhiteSpace(value)) return true;

        var candidate = value.Trim().ToLowerInvariant();
        if (candidate is All or Auth or Shift or Sale or Change)
        {
            kind = candidate;
            return true;
        }

        return false;
    }

    public static string Of(string action) => action switch
    {
        LoginAction => Login,
        LogoutAction => Logout,
        ShiftOpenAction => ShiftOpen,
        ShiftCloseAction => ShiftClose,
        "Sale.Refunded" => SaleRefund,
        "Sale.Printed" or "Sale.Reprinted" => SalePrint,
        "Sale.Paid" or "Sale.PaidWithDiscount" => SalePaid,
        _ => OtherChange
    };
}

/// <summary>Reads the amount, invoice number and reason already stored on an audit row's new values.</summary>
public static class AttendanceEventDetails
{
    public sealed record Details(decimal? Amount, string? InvoiceNumber, string? Note);

    private static readonly string[] AmountKeys = ["total", "amount", "openingCash", "difference", "paidTotal"];
    private static readonly string[] InvoiceKeys = ["invoiceNumber"];
    private static readonly string[] NoteKeys = ["reason", "closingReason", "discountReason"];

    public static Details FromJson(string? newValues)
    {
        if (string.IsNullOrWhiteSpace(newValues)) return new Details(null, null, null);

        try
        {
            using var document = JsonDocument.Parse(newValues);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return new Details(null, null, null);

            return new Details(
                FirstNumber(document.RootElement, AmountKeys),
                FirstText(document.RootElement, InvoiceKeys),
                FirstText(document.RootElement, NoteKeys));
        }
        catch (JsonException)
        {
            // A row written before this screen existed, or with a shape it does not know: show it without details.
            return new Details(null, null, null);
        }
    }

    private static decimal? FirstNumber(JsonElement root, IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase)) continue;
                if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDecimal(out var number))
                    return number;
            }
        }

        return null;
    }

    private static string? FirstText(JsonElement root, IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase)) continue;
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    var text = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }
        }

        return null;
    }
}

/// <summary>Read-only attendance queries. Every list is a single bounded query: no per-row lookups.</summary>
public interface IAttendanceQueries
{
    Task<PagedResult<AttendanceEventDto>> ListEventsAsync(
        AttendanceFilter filter, int page, int pageSize, CancellationToken cancellationToken);

    Task<IReadOnlyList<StaffAttendanceRow>> GetStaffSummaryAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    Task<IReadOnlyList<ShiftAttendanceRow>> GetShiftSummaryAsync(
        DateTimeOffset from, DateTimeOffset to, Guid? staffUserId, CancellationToken cancellationToken);
}
