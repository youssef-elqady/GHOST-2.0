using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Sales;

/// <summary>The cashier quick refund rules (domain, in memory) and the admin alert it raises (EF in-memory, not SQL Server).</summary>
public sealed class StaffRefundTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly AlertThresholds Thresholds = new(500, 50, 20, 3, 200);

    private static (Shift shift, Product cola, Sale sale) Setup(Guid? owner = null)
    {
        var shift = new BusinessDay(new DateOnly(2026, 12, 2)).OpenShift(owner ?? Staff, 100m);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "رصيد", unitCost: 5m);
        var sale = Sale.CheckoutCash(shift, owner ?? Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2m) }, null, null, "k1");
        return (shift, cola, sale);
    }

    [Fact]
    public void Refund_at_4_59_is_allowed_and_at_5_01_is_refused()
    {
        var (shift, _, sale) = Setup();
        sale.EnsureStaffRefundAllowed(Staff, shift, (sale.PaidAt ?? sale.CreatedAt).AddMinutes(4).AddSeconds(59));
        var ex = Assert.Throws<BusinessRuleValidationException>(() => sale.EnsureStaffRefundAllowed(Staff, shift, (sale.PaidAt ?? sale.CreatedAt).AddMinutes(5).AddSeconds(1)));
        Assert.Contains("5 minute", ex.Message);
    }

    [Fact]
    public void Someone_elses_invoice_is_refused()
    {
        var (shift, _, sale) = Setup();
        Assert.Throws<BusinessRuleValidationException>(() => sale.EnsureStaffRefundAllowed(Other, shift, (sale.PaidAt ?? sale.CreatedAt)));
    }

    [Fact]
    public void An_invoice_of_another_shift_is_refused()
    {
        var (_, _, sale) = Setup();
        var laterShift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 50m);
        Assert.Throws<BusinessRuleValidationException>(() => sale.EnsureStaffRefundAllowed(Staff, laterShift, (sale.PaidAt ?? sale.CreatedAt)));
    }

    [Fact]
    public void An_invoice_with_play_time_is_refused()
    {
        var shift = new BusinessDay(new DateOnly(2026, 12, 2)).OpenShift(Staff, 100m);
        var session = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        session.CompleteSession(shift.Id);
        var sale = Sale.CheckoutCash(shift, Staff, "GS-2", Array.Empty<Sale.ProductLine>(), new Sale.GamingLine(session, "Gaming session"), null, "k2");
        var ex = Assert.Throws<BusinessRuleValidationException>(() => sale.EnsureStaffRefundAllowed(Staff, shift, (sale.PaidAt ?? sale.CreatedAt)));
        Assert.Contains("product invoices", ex.Message);
    }

    [Fact]
    public async Task A_cashier_refund_of_own_invoice_raises_an_alert_naming_who_what_and_why()
    {
        var (shift, cola, sale) = Setup();
        sale.RefundAll(Staff, "الزبون غيّر رأيه", true, shift, new Dictionary<Guid, Product> { [cola.Id] = cola });
        var name = Guid.NewGuid().ToString("N");
        await using (var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options))
        {
            db.Shifts.Add(shift); db.Products.Add(cola); db.Sales.Add(sale);
            await db.SaveChangesAsync();
        }
        await using var read = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options);
        var alerts = (await new AlertQueries(read).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds))
            .Where(a => a.Type == AlertTypes.StaffRefund).ToList();
        var alert = Assert.Single(alerts);
        Assert.Equal(Staff, alert.StaffUserId);
        Assert.Equal(sale.Id, alert.EntityId);
        Assert.Equal(40m, alert.Amount);
        Assert.Contains("GS-1", alert.Detail);
        Assert.Contains("كولا", alert.Detail);
        Assert.Contains("الزبون غيّر رأيه", alert.Detail);
    }

    [Fact]
    public async Task An_admin_refund_of_a_cashiers_invoice_raises_no_staff_refund_alert()
    {
        var (shift, cola, sale) = Setup();
        sale.RefundAll(Admin, "complaint", false, shift, new Dictionary<Guid, Product>());
        var name = Guid.NewGuid().ToString("N");
        await using (var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options))
        {
            db.Shifts.Add(shift); db.Products.Add(cola); db.Sales.Add(sale);
            await db.SaveChangesAsync();
        }
        await using var read = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options);
        var alerts = await new AlertQueries(read).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds);
        Assert.DoesNotContain(alerts, a => a.Type == AlertTypes.StaffRefund);
    }
}
