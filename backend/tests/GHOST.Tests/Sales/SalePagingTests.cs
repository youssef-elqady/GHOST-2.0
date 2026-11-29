using System.Runtime.CompilerServices;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Sales;

/// <summary>Proof: the paged invoice list returns disjoint pages in order, with the full total.</summary>
public sealed class SalePagingTests
{
    private sealed class Repo(List<Sale> rows) : ISaleRepository
    {
        public Task<Sale?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Sale?>(null);
        public Task<Sale?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default) => Task.FromResult<Sale?>(null);
        public Task<bool> SessionIsInvoicedAsync(Guid sessionId, CancellationToken ct = default) => Task.FromResult(false);
        public Task<string> NextInvoiceNumberAsync(DateTimeOffset now, CancellationToken ct = default) => Task.FromResult("x");
        public Task<IReadOnlyList<Sale>> ListAsync(Guid? shiftId, SaleStatus? status, Guid? createdById, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Sale>>(rows);
        public Task AddAsync(Sale sale, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static List<Sale> Make(int n) => Enumerable.Range(0, n).Select(_ => (Sale)RuntimeHelpers.GetUninitializedObject(typeof(Sale))).ToList();

    [Fact]
    public async Task Pages_do_not_overlap_and_total_is_the_full_count()
    {
        var rows = Make(120);
        ISaleRepository repo = new Repo(rows);
        var p1 = await repo.ListPageAsync(null, null, null, 0, 50);
        var p2 = await repo.ListPageAsync(null, null, null, 50, 50);
        var p3 = await repo.ListPageAsync(null, null, null, 100, 50);
        Assert.Equal(120, p1.Total);
        Assert.Equal(50, p1.Items.Count);
        Assert.Equal(50, p2.Items.Count);
        Assert.Equal(20, p3.Items.Count);
        var all = p1.Items.Concat(p2.Items).Concat(p3.Items).ToList();
        Assert.Equal(120, all.Distinct().Count());
        Assert.Equal(rows, all);
    }

    [Fact]
    public async Task A_page_past_the_end_is_empty_but_keeps_the_total()
    {
        ISaleRepository repo = new Repo(Make(10));
        var p = await repo.ListPageAsync(null, null, null, 50, 50);
        Assert.Empty(p.Items);
        Assert.Equal(10, p.Total);
    }
}
