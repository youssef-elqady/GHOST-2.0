using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Debts;

/// <summary>The ledger queries must translate to SQL. A fake server is used: the connection fails, but a query SQL Server could never run fails first with a translation error.</summary>
public sealed class DebtStoreTranslationTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("Open", "أحمد")]
    [InlineData("Partial", null)]
    [InlineData("Settled", "GS-1")]
    public async Task LedgerQueries_TranslateToSql(string? status, string? search)
    {
        var options = new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseSqlServer("Server=none.invalid;Database=x;User Id=a;Password=b;TrustServerCertificate=True;Connect Timeout=1").Options;
        await using var db = new GHOSTDbContext(options);
        var store = new DebtStore(db);

        var list = await Record.ExceptionAsync(() => store.ListAsync(status, search));
        var detail = await Record.ExceptionAsync(() => store.GetAsync(Guid.NewGuid()));

        Assert.DoesNotContain("could not be translated", list?.Message ?? string.Empty);
        Assert.DoesNotContain("could not be translated", detail?.Message ?? string.Empty);
    }
}
