using GHOST.Application.Abstractions.Persistence;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GHOST.Tests.Sales;

/// <summary>
/// The production DeadlockRetryRunner builds a DI scope per attempt and resolves a handler that holds the real
/// SqlWriteTransaction (async-disposable only). This uses the same registrations as Program.cs and the real runner.
/// Before the fix, closing the scope threw InvalidOperationException after the work had already finished (and committed).
/// No SQL Server is touched: the DbContext is the EF in-memory provider and the probe never opens a transaction.
/// </summary>
public sealed class DeadlockRetryRunnerDisposalTests
{
    private sealed class Probe
    {
        public Probe(IWriteTransaction transaction) => Transaction = transaction;
        public IWriteTransaction Transaction { get; }
    }

    private static ServiceProvider Build()
    {
        var name = Guid.NewGuid().ToString("N");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<GHOSTDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddScoped<IWriteTransaction, SqlWriteTransaction>();   // same as Program.cs line 92
        services.AddScoped<Probe>();
        services.AddSingleton<IDeadlockRetryRunner, DeadlockRetryRunner>(); // same as Program.cs line 93
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Runner_returns_the_work_result_when_the_handler_holds_the_real_write_transaction()
    {
        await using var provider = Build();
        var runner = provider.GetRequiredService<IDeadlockRetryRunner>();

        var result = await runner.RunAsync<Probe, int>("Test.Op", "k1", (probe, _) => Task.FromResult(probe.Transaction is SqlWriteTransaction ? 42 : 0));

        Assert.Equal(42, result);
    }

    [Fact]
    public async Task Runner_runs_the_work_once_and_leaves_no_second_attempt_behind_on_a_clean_finish()
    {
        await using var provider = Build();
        var runner = provider.GetRequiredService<IDeadlockRetryRunner>();
        var calls = 0;

        await runner.RunAsync<Probe, int>("Test.Op", "k2", (_, _) => { calls++; return Task.FromResult(1); });

        Assert.Equal(1, calls);
    }
}
