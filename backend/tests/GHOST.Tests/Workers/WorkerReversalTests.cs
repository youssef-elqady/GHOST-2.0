using System.Text.Json;
using GHOST.Application.Workers;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Workers;

/// <summary>
/// Undoing a worker withdrawal (admin only). The cash goes back into the drawer of the shift it came out of while that
/// shift is still open, otherwise into the one open shift; the original row is never edited, a reversal row is appended,
/// and a second reversal is refused so the same cash cannot be filled back twice. Every money assertion here reads the
/// stored drawer, not the object the handler happened to touch.
/// </summary>
public sealed class WorkerReversalTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Cashier = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 6);

    private sealed record Taken(WorkerTestWorld World, Guid WorkerId, Guid ShiftId, Guid WithdrawalId);

    /// <summary>A drawer holding <paramref name="opening"/>, a person, and one withdrawal taken out of that drawer.</summary>
    private static async Task<Taken> WithdrawalAsync(decimal opening = 500m, decimal amount = 100m)
    {
        var world = WorkerTestWorld.New();
        var shift = await world.OpenShiftAsync(Day, Cashier, opening);
        var worker = await world.AddWorkerAsync("محمود صبري");
        var recorded = await world.Handler.RecordWithdrawalAsync(
            new RecordWorkerWithdrawalCommand(worker.Id, amount, Cashier, "سلفة", null));
        Assert.True(recorded.IsSuccess, recorded.Error);
        return new Taken(world, worker.Id, shift.Id, recorded.Value!.Id);
    }

    [Fact]
    public async Task A_reversal_puts_the_cash_back_in_the_drawer_of_the_shift_it_came_from()
    {
        // 500 in the drawer, 100 taken out, reversed: the drawer is whole again, and the entry that puts it back is an
        // adjustment in with the reversal category, so the shift's own cash report shows where the money came from.
        var taken = await WithdrawalAsync();
        Assert.Equal(400m, await taken.World.ExpectedCashAsync(taken.ShiftId));

        var result = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "المبلغ غلط", Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(500m, await taken.World.ExpectedCashAsync(taken.ShiftId));
        var reversal = Assert.Single(await taken.World.WithdrawalsAsync(), w => w.ReversalOfId == taken.WithdrawalId);
        var movement = (await taken.World.CashMovementsAsync(taken.ShiftId)).Single(c => c.Id == reversal.CashTransactionId);
        Assert.Equal(CashTransactionType.Adjustment, movement.Type);
        Assert.Equal(CashDirection.In, movement.Direction);
        Assert.Equal(100m, movement.Amount);
        Assert.Equal("WorkerWithdrawalReversal", movement.Category);
        Assert.Contains("المبلغ غلط", movement.Reason);
    }

    [Fact]
    public async Task The_reversal_row_points_at_the_original_and_the_original_is_never_edited()
    {
        // The ledger is append-only: the original keeps its amount, its note and no reason, and the reversal carries the
        // reason and the link. A month listing that adds the two rows together has to come out at zero.
        var taken = await WithdrawalAsync();
        Assert.True((await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "  سلفة مكررة  ", Admin)).IsSuccess);

        var rows = await taken.World.WithdrawalsAsync();
        var original = rows.Single(w => w.Id == taken.WithdrawalId);
        var reversal = rows.Single(w => w.ReversalOfId == taken.WithdrawalId);
        Assert.Equal(2, rows.Count);
        Assert.Null(original.ReversalOfId);
        Assert.Null(original.Reason);
        Assert.Equal(100m, original.Amount);
        Assert.Equal("سلفة", original.Note);
        Assert.Equal(100m, reversal.Amount);
        Assert.Equal(taken.ShiftId, reversal.ShiftId);
        Assert.Equal(Admin, reversal.CreatedById);
        Assert.Equal("سلفة مكررة", reversal.Reason);
    }

    [Fact]
    public async Task An_open_original_shift_wins_over_another_shift_that_is_also_open()
    {
        // The cash goes back where it came from. The other open shift is not touched even though it is open too.
        var taken = await WithdrawalAsync();
        var elsewhere = await taken.World.OpenShiftAsync(Day, Other, 200m);

        Assert.True((await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "تصحيح", Admin)).IsSuccess);

        Assert.Equal(500m, await taken.World.ExpectedCashAsync(taken.ShiftId));
        Assert.Equal(200m, await taken.World.ExpectedCashAsync(elsewhere.Id));
    }

    [Fact]
    public async Task A_closed_original_shift_hands_the_cash_to_the_one_open_shift()
    {
        // The original drawer is closed and counted; the cash cannot go back into it. With exactly one shift open the
        // reversal lands there, and the closed shift keeps the figure it was closed on.
        var taken = await WithdrawalAsync();
        await taken.World.CloseShiftAsync(taken.ShiftId, 400m);
        var open = await taken.World.OpenShiftAsync(Day.AddDays(1), Other, 200m);

        var result = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "تصحيح", Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(300m, await taken.World.ExpectedCashAsync(open.Id));
        Assert.Equal(400m, await taken.World.ExpectedCashAsync(taken.ShiftId));
        var reversal = Assert.Single(await taken.World.WithdrawalsAsync(), w => w.ReversalOfId == taken.WithdrawalId);
        Assert.Equal(open.Id, reversal.ShiftId);
    }

    [Fact]
    public async Task A_closed_original_shift_cannot_be_reversed_while_two_shifts_are_open()
    {
        // Two open drawers means the handler cannot know which one should hold the money, so it refuses instead of picking.
        var taken = await WithdrawalAsync();
        await taken.World.CloseShiftAsync(taken.ShiftId, 400m);
        var first = await taken.World.OpenShiftAsync(Day.AddDays(1), Cashier, 100m);
        var second = await taken.World.OpenShiftAsync(Day.AddDays(1), Other, 100m);

        var result = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "تصحيح", Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("not exactly one open shift", result.Error);
        Assert.Single(await taken.World.WithdrawalsAsync());
        Assert.Equal(100m, await taken.World.ExpectedCashAsync(first.Id));
        Assert.Equal(100m, await taken.World.ExpectedCashAsync(second.Id));
    }

    [Fact]
    public async Task A_closed_original_shift_cannot_be_reversed_with_no_shift_open()
    {
        var taken = await WithdrawalAsync();
        await taken.World.CloseShiftAsync(taken.ShiftId, 400m);

        var result = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "تصحيح", Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("not exactly one open shift", result.Error);
        Assert.Single(await taken.World.WithdrawalsAsync());
        Assert.Equal(400m, await taken.World.ExpectedCashAsync(taken.ShiftId));
    }

    [Fact]
    public async Task A_reason_is_required_and_nothing_moves_without_one()
    {
        var taken = await WithdrawalAsync();

        var blank = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "   ", Admin);
        var missing = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, null, Admin);

        Assert.False(blank.IsSuccess);
        Assert.Equal("A reason is required to reverse a withdrawal.", blank.Error);
        Assert.False(missing.IsSuccess);
        Assert.Single(await taken.World.WithdrawalsAsync());
        Assert.Equal(400m, await taken.World.ExpectedCashAsync(taken.ShiftId));
    }

    [Fact]
    public async Task An_empty_actor_is_refused()
    {
        var taken = await WithdrawalAsync();

        var result = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "تصحيح", Guid.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal("The acting user is required.", result.Error);
        Assert.Single(await taken.World.WithdrawalsAsync());
        Assert.Equal(400m, await taken.World.ExpectedCashAsync(taken.ShiftId));
    }

    [Fact]
    public async Task The_same_withdrawal_cannot_be_reversed_twice()
    {
        // Reversing twice would put the same 100 back in the drawer twice: 500 becomes 600 out of nothing.
        var taken = await WithdrawalAsync();
        Assert.True((await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "تصحيح", Admin)).IsSuccess);

        var again = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "تصحيح تاني", Admin);

        Assert.False(again.IsSuccess);
        Assert.Equal("This withdrawal was already reversed.", again.Error);
        Assert.Equal(500m, await taken.World.ExpectedCashAsync(taken.ShiftId));
        Assert.Equal(2, (await taken.World.WithdrawalsAsync()).Count);
    }

    [Fact]
    public async Task A_reversal_row_cannot_be_reversed()
    {
        // The reversal is the end of the story: undoing an undo would need a new withdrawal, not a third row.
        var taken = await WithdrawalAsync();
        Assert.True((await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "تصحيح", Admin)).IsSuccess);
        var reversalId = (await taken.World.WithdrawalsAsync()).Single(w => w.ReversalOfId == taken.WithdrawalId).Id;

        var result = await taken.World.Handler.ReverseWithdrawalAsync(reversalId, "تصحيح", Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("Withdrawal was not found.", result.Error);
        Assert.Equal(500m, await taken.World.ExpectedCashAsync(taken.ShiftId));
    }

    [Fact]
    public async Task An_unknown_withdrawal_is_refused()
    {
        var taken = await WithdrawalAsync();

        var result = await taken.World.Handler.ReverseWithdrawalAsync(Guid.NewGuid(), "تصحيح", Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("Withdrawal was not found.", result.Error);
        Assert.Equal(400m, await taken.World.ExpectedCashAsync(taken.ShiftId));
    }

    [Fact]
    public async Task A_reason_longer_than_the_note_limit_is_refused_and_the_drawer_is_left_alone()
    {
        // The refusal comes from the domain after the movement was built, so this is also the proof that a refused
        // reversal leaves nothing half-written: no cash movement, no row.
        var taken = await WithdrawalAsync();
        var tooLong = new string('x', 301);

        var result = await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, tooLong, Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("cannot exceed 300", result.Error);
        Assert.Single(await taken.World.WithdrawalsAsync());
        Assert.Equal(400m, await taken.World.ExpectedCashAsync(taken.ShiftId));
        Assert.Equal(2, (await taken.World.CashMovementsAsync(taken.ShiftId)).Count);
    }

    [Fact]
    public async Task The_reversal_is_audited_with_its_reason_and_the_amount()
    {
        var taken = await WithdrawalAsync();
        Assert.True((await taken.World.Handler.ReverseWithdrawalAsync(taken.WithdrawalId, "المبلغ غلط", Admin)).IsSuccess);

        var entry = Assert.Single(taken.World.Audit.Entries, e => e.Action == "Worker.WithdrawalReversed");
        Assert.Equal(Admin, entry.Actor);
        Assert.Equal(taken.WorkerId.ToString(), entry.EntityId);
        using var json = JsonDocument.Parse(entry.Json!);
        Assert.Equal(taken.WithdrawalId, json.RootElement.GetProperty("withdrawalId").GetGuid());
        Assert.Equal(100m, json.RootElement.GetProperty("amount").GetDecimal());
        Assert.Equal("المبلغ غلط", json.RootElement.GetProperty("reason").GetString());
    }
}
