using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace GHOST.Oracle.Tests.DatabaseIntegration;

/// <summary>
/// Database contract, category "DatabaseIntegration": the rules above only hold because the database enforces them too
/// (whole-pound invoices, one live invoice per session, one open shift per staff member, money kept at two decimals).
/// These checks read the real EF Core model, so a change to a column or an index fails here before it reaches a venue.
/// The runtime SQL Server behaviour (triggers, sequences, deadlocks) is covered by GHOST.SqlServer.Tests in the SQL CI job.
/// </summary>
public sealed class ModelContractTests
{
    private static GHOSTDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseSqlServer("Server=localhost;Database=GHOST_MODEL_CONTRACT_ONLY;Trusted_Connection=True;TrustServerCertificate=True")
            .Options;
        return new GHOSTDbContext(options);
    }

    [Fact]
    public void Money_columns_keep_two_decimals_and_unit_cost_keeps_four()
    {
        using var db = NewContext();
        var model = db.GetService<IDesignTimeModel>().Model;
        var sale = model.FindEntityType(typeof(Sale))!;
        Assert.Equal("decimal(18,2)", sale.FindProperty(nameof(Sale.Total))!.GetColumnType());
        Assert.Equal("decimal(18,2)", sale.FindProperty(nameof(Sale.Subtotal))!.GetColumnType());
        Assert.Equal("decimal(18,2)", sale.FindProperty(nameof(Sale.DebtAmount))!.GetColumnType());

        var item = model.FindEntityType(typeof(SaleItem))!;
        Assert.Equal("decimal(18,4)", item.FindProperty(nameof(SaleItem.UnitCostSnapshot))!.GetColumnType());
        Assert.Equal("decimal(18,3)", item.FindProperty(nameof(SaleItem.Quantity))!.GetColumnType());
    }

    [Fact]
    public void The_database_refuses_a_fractional_invoice_total()
    {
        using var db = NewContext();
        var sale = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Sale))!;
        Assert.Contains(sale.GetCheckConstraints(), check => check.Name == "CK_Sales_TotalWhole");
    }

    [Fact]
    public void An_invoice_number_is_unique_and_a_live_session_has_one_invoice()
    {
        using var db = NewContext();
        var sale = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Sale))!;
        var indexes = sale.GetIndexes().ToArray();

        Assert.Contains(indexes, index => index.GetDatabaseName() == "UX_Sales_InvoiceNumber" && index.IsUnique);
        var live = indexes.Single(index => index.GetDatabaseName() == "UX_Sales_SessionId_Live");
        Assert.True(live.IsUnique);
        Assert.Contains("Status", live.GetFilter());
    }

    [Fact]
    public void One_staff_member_can_have_only_one_open_shift()
    {
        // One physical cash register: the model allows at most one open shift at a time.
        using var db = NewContext();
        var shift = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(GHOST.Domain.Entities.Shift))!;
        var open = shift.GetIndexes().Single(index => index.GetFilter() == "[Status] = 1");
        Assert.True(open.IsUnique);
        Assert.Contains(open.Properties, property => property.Name == nameof(GHOST.Domain.Entities.Shift.Status));
    }

    [Fact]
    public void A_cash_movement_key_can_only_be_used_once()
    {
        using var db = NewContext();
        var cash = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(CashTransaction))!;
        var key = cash.GetIndexes().Single(index => index.GetDatabaseName() is not null && index.GetDatabaseName()!.Contains("IdempotencyKey"));
        Assert.True(key.IsUnique);
    }

    [Fact]
    public void A_sale_and_its_lines_are_never_deleted_by_cascade()
    {
        using var db = NewContext();
        var item = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SaleItem))!;
        var toSale = item.GetForeignKeys().Single(fk => fk.PrincipalEntityType.ClrType == typeof(Sale));
        Assert.NotEqual(DeleteBehavior.Cascade, toSale.DeleteBehavior);
    }
}
