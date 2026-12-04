using System.Security.Cryptography;
using System.Text;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;

namespace GHOST.Application.Debts;

public sealed record PayPersonDebtCommand(
    string Key,
    decimal Amount,
    Guid AdminUserId,
    string? Note,
    string? IdempotencyKey,
    /// <summary>The balance the screen was showing. When another window changed it, the payment is refused instead of
    /// quietly landing on a number the admin never saw (owner, 3 Dec 23:56).</summary>
    decimal? ExpectedRemaining = null);

/// <summary>
/// What a payment against one person did, source by source, as it stands after the payment.
/// <paramref name="Replay"/> is true when this key had already been used: nothing moved, and the numbers are the
/// person's balance as it stands now.
/// </summary>
public sealed record PersonDebtPaymentResult(
    string Key,
    decimal Paid,
    decimal Remaining,
    IReadOnlyList<DebtSourceRow> Sources,
    bool Replay = false);

/// <summary>
/// Paying a person, not a row (owner, 3 Dec 23:36). The amount clears that person's oldest source first, and each slice is
/// a normal payment on that source: the same cash movement into the open drawer, the same settlement row, the same audit
/// entry. Nothing is merged, so every source keeps its own history and the person's total is the sum of them.
/// The answer is built from the slices this call wrote, not by re-reading the open debts: a source paid in full leaves the
/// open list, and he still wants to see it in the breakdown with what was paid against it.
/// </summary>
public sealed class PeopleDebtPaymentHandler
{
    private readonly IPeopleDebtQueries _people;
    private readonly DebtsHandler _invoices;
    private readonly ManualDebtsHandler _manual;
    private readonly IAtomicUnitOfWork _atomic;

    /// <summary>
    /// The wrapper is a required dependency (review P0-1): as an optional parameter it defaulted to null whenever the
    /// container had no registration, and the payment silently ran outside a transaction. Now a missing registration is a
    /// startup failure, not a half-paid person.
    /// </summary>
    public PeopleDebtPaymentHandler(IPeopleDebtQueries people, DebtsHandler invoices, ManualDebtsHandler manual, IAtomicUnitOfWork atomic)
    {
        _people = people;
        _invoices = invoices;
        _manual = manual;
        _atomic = atomic;
    }

    public async Task<Result<PersonDebtPaymentResult>> PayAsync(PayPersonDebtCommand command, CancellationToken cancellationToken = default)
    {
        if (command.AdminUserId == Guid.Empty)
            return Result<PersonDebtPaymentResult>.Failure("The acting user is required.");
        if (command.Amount <= 0 || decimal.Round(command.Amount, 2) != command.Amount)
            return Result<PersonDebtPaymentResult>.Failure("The amount must be greater than zero with at most two decimal places.");

        // The same tap sent twice is answered before anything is measured against the balance or looked up as an open debt:
        // after the first tap the remaining has moved (or the person has nothing open at all), and a replay must return the
        // original outcome, never a stale-balance refusal and never a fresh zero (browser run zz14; review P1-4, P2-5).
        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        if (key is not null && await _people.HasPaymentWithKeyAsync(SliceKey(key, 0), cancellationToken))
            return Result<PersonDebtPaymentResult>.Success(await ReplayAsync(command.Key, key, cancellationToken));

        var person = (await _people.ListAsync(null, cancellationToken)).FirstOrDefault(p => p.Key == command.Key);
        if (person is null)
            return Result<PersonDebtPaymentResult>.Failure("That person has no open debt.");

        if (command.Amount > person.Remaining)
            return Result<PersonDebtPaymentResult>.Failure(
                $"The payment is more than the remaining debt ({person.Remaining:0.00}).");
        if (command.ExpectedRemaining is { } shown && decimal.Round(shown, 2) != decimal.Round(person.Remaining, 2))
            return Result<PersonDebtPaymentResult>.Failure(
                $"The balance changed in another window: it is now {person.Remaining:0.00}. Refresh and check before paying.");

        // Oldest first: the debt that has been waiting longest is cleared first, and the rest carries on to the next one.
        var plan = new List<(DebtSourceRow Source, decimal Part)>();
        var left = command.Amount;
        foreach (var source in person.Sources.OrderBy(s => s.At))
        {
            if (left <= 0)
                break;
            var part = source.Remaining > 0 ? Math.Min(left, source.Remaining) : 0m;
            if (part <= 0)
                continue;
            plan.Add((source, part));
            left -= part;
        }

        // Every slice is a normal payment, and the whole person payment is one transaction: if one source refuses, nothing
        // of the payment stays behind (review P1-4). Before this, the slices that had already been saved stayed saved, and a
        // retry with the same key then answered "paid 0" while the rest of the money never moved.
        var outcome = await ApplySlicesAsync(command, plan, key, cancellationToken);
        if (!outcome.Commit)
            return Result<PersonDebtPaymentResult>.Failure(outcome.Error!);
        var paid = outcome.Paid;

        var after = person.Sources
            .Select(s => paid.TryGetValue(s.Id, out var part)
                ? s with { Paid = s.Paid + part, Remaining = s.Remaining - part }
                : s)
            .ToList();

        return Result<PersonDebtPaymentResult>.Success(new PersonDebtPaymentResult(
            command.Key, command.Amount, person.Remaining - command.Amount, after));
    }

    private async Task<(bool Commit, Dictionary<Guid, decimal> Paid, string? Error)> ApplySlicesAsync(
        PayPersonDebtCommand command,
        IReadOnlyList<(DebtSourceRow Source, decimal Part)> plan,
        string? key,
        CancellationToken cancellationToken)
    {
        async Task<(bool Commit, (Dictionary<Guid, decimal> Paid, string? Error) Value)> Work(CancellationToken ct)
        {
            var applied = new Dictionary<Guid, decimal>();
            for (var index = 0; index < plan.Count; index++)
            {
                var (source, part) = plan[index];
                var sourceKey = key is null ? null : SliceKey(key, index);
                string? error = null;
                if (source.Kind == "Invoice")
                {
                    var appliedInvoice = await _invoices.RecordPaymentAsync(
                        new RecordDebtPaymentCommand(source.Id, part, command.AdminUserId, command.Note, sourceKey), ct);
                    if (!appliedInvoice.IsSuccess) error = appliedInvoice.Error;
                }
                else
                {
                    var appliedManual = await _manual.SettleAsync(
                        new SettleManualDebtCommand(source.Id, part, command.AdminUserId, command.Note, sourceKey), ct);
                    if (!appliedManual.IsSuccess) error = appliedManual.Error;
                }
                if (error is not null)
                    return (false, (applied, $"Stopped at {source.Label}: {error} Nothing of this payment was recorded."));
                applied[source.Id] = part;
            }
            return (true, (applied, null));
        }

        var transacted = await _atomic.InTransactionAsync<(Dictionary<Guid, decimal> Paid, string? Error)>(Work, cancellationToken);
        return (transacted.Commit, transacted.Value.Paid, transacted.Value.Error);
    }

    /// <summary>
    /// The original outcome of a payment already recorded under this key: the amount it actually moved, summed from the
    /// slices it wrote. The person may have nothing open any more (an exact settlement), in which case the balance is zero
    /// and there is no breakdown to show - but it is still a replay, not a new payment.
    /// </summary>
    private async Task<PersonDebtPaymentResult> ReplayAsync(string personKey, string key, CancellationToken cancellationToken)
    {
        var paid = 0m;
        for (var index = 0; index < 64; index++)
        {
            var amount = await _people.PaidWithKeyAsync(SliceKey(key, index), cancellationToken);
            if (amount is null)
                break;
            paid += amount.Value;
        }
        var person = (await _people.ListAsync(null, cancellationToken)).FirstOrDefault(p => p.Key == personKey);
        return new PersonDebtPaymentResult(personKey, paid, person?.Remaining ?? 0m, person?.Sources ?? Array.Empty<DebtSourceRow>(), Replay: true);
    }

    /// <summary>
    /// A slice key that fits the 64-character limit whatever the admin's key was, with room for the prefixes the two
    /// payment handlers add (manual-debt:): the key is hashed with the slice's position, so the same request produces the
    /// same slice keys on every retry and a different request never collides.
    /// </summary>
    private static string SliceKey(string key, int index)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{key}|{index}"));
        return "p" + Convert.ToHexString(digest)[..39].ToLowerInvariant();
    }
}
