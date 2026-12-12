using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Sales;

/// <summary>Proof (no database) for the deadlock retry rules and lock name rules in docs/design/DEADLOCK-1205-DESIGN-AR.md.</summary>
public sealed class DeadlockProtocolTests
{
    private static Task<int> Run(Func<int, Task<int>> attempt, List<DeadlockRetryEvent>? events = null)
        => DeadlockRetry.ExecuteAsync("Test.Op", (n, _) => attempt(n),
            e => { events?.Add(e); return Task.CompletedTask; }, CancellationToken.None, () => 1);

    [Fact]
    public async Task A_deadlock_victim_runs_the_whole_operation_again_and_succeeds()
    {
        var events = new List<DeadlockRetryEvent>();
        var attempts = 0;
        var result = await Run(n => { attempts++; return n == 1 ? throw new RetryableDeadlockException("v") : Task.FromResult(42); }, events);
        Assert.Equal(42, result);
        Assert.Equal(2, attempts);
        Assert.Single(events);
        Assert.Equal(1, events[0].Attempt);
        Assert.Equal(1205, events[0].ErrorNumber);
    }

    [Fact]
    public void The_wait_grows_between_attempts_instead_of_being_one_flat_delay()
    {
        // Owner, 12 Dec 2026: a short, GRADUATED delay. 100 ms before the second attempt, 300 ms before the third, plus the
        // jitter the caller supplies. Raising a timeout is not part of this and never will be.
        Assert.Equal(101, DeadlockRetry.DelayFor(1, 1));
        Assert.Equal(301, DeadlockRetry.DelayFor(2, 1));
        Assert.True(DeadlockRetry.DelayFor(2, 0) > DeadlockRetry.DelayFor(1, 0));
    }

    [Fact]
    public async Task A_deadlock_wrapped_in_DbUpdateException_is_retried()
    {
        var attempts = 0;
        var result = await Run(n => { attempts++; return n < 3 ? throw new DbUpdateException("x", new RetryableDeadlockException("v")) : Task.FromResult(7); });
        Assert.Equal(7, result);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task After_three_attempts_it_gives_up_with_a_clear_error_and_keeps_the_original_cause()
    {
        var attempts = 0;
        var original = new RetryableDeadlockException("victim");
        var error = await Assert.ThrowsAsync<PersistenceConflictException>(() => Run(_ => { attempts++; throw original; }));
        Assert.Equal(3, attempts);
        Assert.Same(original, error.InnerException);
    }

    [Fact]
    public async Task Nothing_but_a_deadlock_is_retried()
    {
        foreach (Exception other in new Exception[]
        {
            new InvalidOperationException("boom"),
            new PersistenceConflictException("unique key"),
            new DbUpdateConcurrencyException("rowversion"),
            new DbUpdateException("save failed"),
            new TimeoutException("timeout"),
        })
        {
            var attempts = 0;
            var thrown = await Assert.ThrowsAsync(other.GetType(), () => Run(_ => { attempts++; throw other; }));
            Assert.Same(other, thrown);
            Assert.Equal(1, attempts);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Granted_lock_results(int code) => Assert.Equal(KeyLockResult.Acquired, SqlWriteTransaction.Interpret(code));

    [Fact]
    public void Lock_timeout_is_reported_so_nothing_gets_written() => Assert.Equal(KeyLockResult.TimedOut, SqlWriteTransaction.Interpret(-1));

    [Fact]
    public void Minus_three_is_a_deadlock_victim_that_the_runner_retries()
    {
        var error = Assert.Throws<RetryableDeadlockException>(() => SqlWriteTransaction.Interpret(-3));
        Assert.True(DeadlockRetry.IsDeadlock(error));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-999)]
    [InlineData(-5)]
    public void Other_lock_results_are_errors_not_silent_success(int code)
    {
        var error = Record.Exception(() => SqlWriteTransaction.Interpret(code));
        Assert.NotNull(error);
        Assert.False(DeadlockRetry.IsDeadlock(error!));
    }

    [Fact]
    public void Same_key_in_any_case_or_with_spaces_gets_the_same_lock_and_other_keys_do_not()
    {
        Assert.Equal(IdempotencyLockNames.Sale("Abc-1"), IdempotencyLockNames.Sale("  abc-1 "));
        Assert.NotEqual(IdempotencyLockNames.Sale("abc-1"), IdempotencyLockNames.Sale("abc-2"));
        var u1 = Guid.NewGuid();
        var u2 = Guid.NewGuid();
        Assert.Equal(IdempotencyLockNames.StockReceipt(u1, "K"), IdempotencyLockNames.StockReceipt(u1, "k"));
        Assert.NotEqual(IdempotencyLockNames.StockReceipt(u1, "k"), IdempotencyLockNames.StockReceipt(u2, "k"));
        Assert.NotEqual(IdempotencyLockNames.Sale("k"), IdempotencyLockNames.StockReceipt(u1, "k"));
        Assert.True(IdempotencyLockNames.Sale(new string('x', 5000)).Length <= 255);
    }
}
