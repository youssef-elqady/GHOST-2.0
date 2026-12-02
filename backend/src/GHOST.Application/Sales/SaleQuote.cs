namespace GHOST.Application.Sales;

/// <summary>A price preview for a checkout that has not happened yet. Nothing is written, reserved or charged.</summary>
public sealed record QuoteCommand(
    Guid ShiftId,
    Guid ActorUserId,
    bool ActorIsAdmin,
    IReadOnlyList<SaleLineInput> Lines,
    Guid? SessionId,
    DiscountRequest? Discount,
    bool SpecialPrice = false);

public sealed record QuoteLineDto(
    Guid ProductId,
    string Name,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    bool TrackStock,
    decimal StockAvailable,
    bool StockSufficient);

public sealed record SaleQuoteDto(
    IReadOnlyList<QuoteLineDto> Lines,
    Guid? SessionId,
    decimal? GamingAmount,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal Total,
    IReadOnlyList<string> Warnings);
