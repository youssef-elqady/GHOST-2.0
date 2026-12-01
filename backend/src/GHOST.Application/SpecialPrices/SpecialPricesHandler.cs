using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.SpecialPrices;

public sealed record SpecialProductRow(Guid ProductId, string Name, decimal SalePrice, decimal? SpecialPrice);
public sealed record SpecialRateRow(Guid RateId, string DeviceName, string PlayType, decimal HourlyRate, decimal? SpecialHourlyRate);
public sealed record SpecialPriceList(IReadOnlyList<SpecialProductRow> Products, IReadOnlyList<SpecialRateRow> DeviceRates);
public sealed record SpecialUse(Guid SaleId, string InvoiceNumber, DateTimeOffset At, string CustomerName, string? CashierName, decimal Total, decimal Difference);
public sealed record SpecialUsesDay(string Date, IReadOnlyList<SpecialUse> Items, int Count, decimal TotalDifference);

public interface ISpecialPriceStore
{
    Task<IReadOnlyList<SpecialProductRow>> ListProductsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SpecialRateRow>> ListRatesAsync(CancellationToken cancellationToken = default);
    Task<Product?> GetProductAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<DeviceRate?> GetRateAsync(Guid rateId, CancellationToken cancellationToken = default);
    Task<string> DeviceNameForRateAsync(Guid deviceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SpecialUse>> UsesBetweenAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken cancellationToken = default);
}

/// <summary>The special price list. Admin only: staff never read or change it, they only tick the box when selling.</summary>
public sealed class SpecialPricesHandler
{
    private readonly ISpecialPriceStore _store;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    public SpecialPricesHandler(ISpecialPriceStore store, IUnitOfWork unitOfWork, IAuditTrail audit)
    {
        _store = store;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    public async Task<SpecialPriceList> ListAsync(CancellationToken cancellationToken = default)
        => new(await _store.ListProductsAsync(cancellationToken), await _store.ListRatesAsync(cancellationToken));

    public async Task<Result<SpecialProductRow>> SetProductAsync(Guid productId, decimal? specialPrice, Guid adminUserId, CancellationToken cancellationToken = default)
    {
        var product = await _store.GetProductAsync(productId, cancellationToken);
        if (product is null)
            return Result<SpecialProductRow>.Failure("Product was not found.");
        // ASSUMPTION: a "special" price above the normal price makes no sense, so it is refused.
        if (specialPrice is { } p && p > product.SalePrice)
            return Result<SpecialProductRow>.Failure($"The special price cannot be above the normal price ({product.SalePrice:N2}).");
        var before = product.SpecialPrice;
        try { product.SetSpecialPrice(specialPrice); }
        catch (BusinessRuleValidationException ex) { return Result<SpecialProductRow>.Failure(ex.Message); }
        _audit.Record(adminUserId, "SpecialPrice.ProductSet", "Product", product.Id.ToString(), JsonSerializer.Serialize(new { before, after = specialPrice }));
        try { await _unitOfWork.SaveChangesAsync(cancellationToken); }
        catch (PersistenceConflictException) { return Result<SpecialProductRow>.Failure("The product changed meanwhile. Refresh and try again."); }
        return Result<SpecialProductRow>.Success(new SpecialProductRow(product.Id, product.Name, product.SalePrice, product.SpecialPrice));
    }

    public async Task<Result<SpecialRateRow>> SetRateAsync(Guid rateId, decimal? specialHourlyRate, Guid adminUserId, CancellationToken cancellationToken = default)
    {
        var rate = await _store.GetRateAsync(rateId, cancellationToken);
        if (rate is null)
            return Result<SpecialRateRow>.Failure("Device rate was not found.");
        if (specialHourlyRate is { } r && r > rate.HourlyRate)
            return Result<SpecialRateRow>.Failure($"The special rate cannot be above the normal rate ({rate.HourlyRate:N2}).");
        var before = rate.SpecialHourlyRate;
        try { rate.SetSpecialHourlyRate(specialHourlyRate); }
        catch (BusinessRuleValidationException ex) { return Result<SpecialRateRow>.Failure(ex.Message); }
        _audit.Record(adminUserId, "SpecialPrice.RateSet", "DeviceRate", rate.Id.ToString(), JsonSerializer.Serialize(new { before, after = specialHourlyRate }));
        try { await _unitOfWork.SaveChangesAsync(cancellationToken); }
        catch (PersistenceConflictException) { return Result<SpecialRateRow>.Failure("The rate changed meanwhile. Refresh and try again."); }
        var deviceName = await _store.DeviceNameForRateAsync(rate.DeviceId, cancellationToken);
        return Result<SpecialRateRow>.Success(new SpecialRateRow(rate.Id, deviceName, rate.PlayType.ToString(), rate.HourlyRate, rate.SpecialHourlyRate));
    }

    /// <summary>Every special-price invoice on one shop day (Africa/Cairo calendar day, the same rule as the reports).</summary>
    public async Task<Result<SpecialUsesDay>> UsesAsync(string? date, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var zone = GHOST.Application.Reports.ReportDays.Cairo();
        DateOnly day;
        if (string.IsNullOrWhiteSpace(date)) day = GHOST.Application.Reports.ReportDays.LocalDay(now, zone);
        else if (!DateOnly.TryParseExact(date.Trim(), "yyyy-MM-dd", out day)) return Result<SpecialUsesDay>.Failure("The date must look like 2026-12-01.");
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue)));
        var nextDay = day.AddDays(1);
        var end = new DateTimeOffset(nextDay.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(nextDay.ToDateTime(TimeOnly.MinValue)));
        var items = await _store.UsesBetweenAsync(start, end, cancellationToken);
        return Result<SpecialUsesDay>.Success(new SpecialUsesDay(day.ToString("yyyy-MM-dd"), items, items.Count, items.Sum(i => i.Difference)));
    }
}
