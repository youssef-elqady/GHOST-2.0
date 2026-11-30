using GHOST.Application.Reads;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>The session list (with end time and invoice) must translate to SQL. A fake server is used: the connection fails, but an untranslatable query fails first.</summary>
public sealed class SessionListTranslationTests
{
    [Fact]
    public async Task SessionList_Translates()
    {
        var options = new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseSqlServer("Server=none.invalid;Database=x;User Id=a;Password=b;TrustServerCertificate=True;Connect Timeout=1").Options;
        await using var db = new GHOSTDbContext(options);
        var queries = new OperationsReadQueries(db);

        var error = await Record.ExceptionAsync(() => queries.ListSessionsAsync(new SessionFilter(null, null, null, null, null), null, 1, 25, CancellationToken.None));

        Assert.DoesNotContain("could not be translated", error?.Message ?? string.Empty);
    }
}
