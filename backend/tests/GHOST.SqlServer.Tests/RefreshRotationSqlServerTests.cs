using System.Collections.Concurrent;
using GHOST.API.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Proof for the ten-second replay grace on a real SQL Server, where two refreshes carrying the same cookie are two
/// connections and two serializable transactions instead of one sequential call. What has to hold: neither caller
/// loses the session, the family stays alive, and a token consumed before the window is still a replay.
/// </summary>
public sealed class RefreshRotationSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public RefreshRotationSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static RefreshTokenService NewService(GHOST.Infrastructure.Persistence.GHOSTDbContext db) =>
        new(db, Options.Create(new RefreshTokenOptions()), TimeProvider.System);

    [ScratchFact]
    public async Task Two_refreshes_with_the_same_cookie_neither_lose_the_session_nor_kill_the_family()
    {
        var userId = await ScratchDb.SeedUserAsync("rtg");

        IssuedRefreshToken start;
        await using (var seed = ScratchDb.NewContext())
            start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failures = new ConcurrentBag<string>();

        async Task<RefreshResult?> RefreshAsync()
        {
            await using var db = ScratchDb.NewContext();
            var service = NewService(db);
            await gate.Task;
            try { return await service.RotateAsync(start.RawValue, CancellationToken.None); }
            catch (Exception exception) { failures.Add(exception.GetType().Name + ": " + exception.Message); return null; }
        }

        var calls = new[] { RefreshAsync(), RefreshAsync() };
        gate.SetResult();
        var results = await Task.WhenAll(calls);

        _output.WriteLine("failures: " + (failures.IsEmpty ? "none" : string.Join(" | ", failures)));
        foreach (var result in results)
            _output.WriteLine("outcome: " + (result is null ? "exception" : result.Outcome.ToString()));

        Assert.Empty(failures);
        Assert.All(results, result =>
        {
            Assert.NotNull(result);
            Assert.Equal(RefreshOutcome.Rotated, result!.Outcome);
            Assert.NotNull(result.Replacement);
        });

        await using var check = ScratchDb.NewContext();
        Assert.True(await NewService(check).IsFamilyActiveAsync(userId, start.FamilyId, CancellationToken.None));

        var now = DateTimeOffset.UtcNow;
        var live = await check.RefreshTokens.CountAsync(
            token => token.FamilyId == start.FamilyId
                     && token.RevokedAt == null
                     && token.ConsumedAt == null
                     && token.ExpiresAt > now,
            CancellationToken.None);
        _output.WriteLine("live tokens left in the family: " + live);
        Assert.Equal(1, live);
    }

    [ScratchFact]
    public async Task Three_refreshes_of_one_cookie_never_throw_and_never_leave_more_than_one_live_token()
    {
        var userId = await ScratchDb.SeedUserAsync("rt3");

        IssuedRefreshToken start;
        await using (var seed = ScratchDb.NewContext())
            start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failures = new ConcurrentBag<string>();

        async Task<RefreshResult?> RefreshAsync()
        {
            await using var db = ScratchDb.NewContext();
            var service = NewService(db);
            await gate.Task;
            try { return await service.RotateAsync(start.RawValue, CancellationToken.None); }
            catch (Exception exception) { failures.Add(exception.GetType().Name + ": " + exception.Message); return null; }
        }

        var calls = new[] { RefreshAsync(), RefreshAsync(), RefreshAsync() };
        gate.SetResult();
        var results = await Task.WhenAll(calls);

        foreach (var result in results)
            _output.WriteLine("outcome: " + (result is null ? "exception" : result.Outcome.ToString()));
        _output.WriteLine("failures: " + (failures.IsEmpty ? "none" : string.Join(" | ", failures)));

        // A collision is allowed to answer Busy so the page retries; it is never allowed to throw, and it is never
        // allowed to sign the page out.
        Assert.Empty(failures);
        Assert.All(results, result =>
        {
            Assert.NotNull(result);
            Assert.True(
                result!.Outcome is RefreshOutcome.Rotated or RefreshOutcome.Busy,
                "a caller gets a token or a retry, never a replay and never an exception");
        });
        Assert.Contains(results, result => result!.Outcome == RefreshOutcome.Rotated);

        await using var check = ScratchDb.NewContext();
        Assert.True(await NewService(check).IsFamilyActiveAsync(userId, start.FamilyId, CancellationToken.None));

        var now = DateTimeOffset.UtcNow;
        var live = await check.RefreshTokens.CountAsync(
            token => token.FamilyId == start.FamilyId
                     && token.RevokedAt == null
                     && token.ConsumedAt == null
                     && token.ExpiresAt > now,
            CancellationToken.None);
        _output.WriteLine("live tokens left in the family: " + live);
        Assert.Equal(1, live);
    }

    [ScratchFact]
    public async Task Revoking_one_users_sessions_leaves_another_users_family_alone()
    {
        var mineUserId = await ScratchDb.SeedUserAsync("rva");
        var otherUserId = await ScratchDb.SeedUserAsync("rvb");

        IssuedRefreshToken mine;
        IssuedRefreshToken other;
        await using (var seed = ScratchDb.NewContext())
        {
            var service = NewService(seed);
            mine = await service.StartFamilyAsync(mineUserId, CancellationToken.None);
            other = await service.StartFamilyAsync(otherUserId, CancellationToken.None);
        }

        int revoked;
        await using (var revoke = ScratchDb.NewContext())
            revoked = await NewService(revoke).RevokeAllForUserAsync(
                mineUserId, RefreshTokenService.SessionsRevokedReason, CancellationToken.None);

        _output.WriteLine("tokens revoked: " + revoked);
        Assert.True(revoked >= 1, "the set-based revoke must actually update this user's rows");

        await using var check = ScratchDb.NewContext();
        var checker = NewService(check);
        Assert.False(
            await checker.IsFamilyActiveAsync(mineUserId, mine.FamilyId, CancellationToken.None),
            "the revoked user's family must be inactive");
        Assert.True(
            await checker.IsFamilyActiveAsync(otherUserId, other.FamilyId, CancellationToken.None),
            "another user's family must not be touched by this revoke");

        var now = DateTimeOffset.UtcNow;
        var otherLive = await check.RefreshTokens.CountAsync(
            token => token.FamilyId == other.FamilyId
                     && token.RevokedAt == null
                     && token.ConsumedAt == null
                     && token.ExpiresAt > now,
            CancellationToken.None);
        Assert.Equal(1, otherLive);

        // And the untouched user's token still rotates: the revoke did not quietly consume it either.
        await using var rotate = ScratchDb.NewContext();
        var rotated = await NewService(rotate).RotateAsync(other.RawValue, CancellationToken.None);
        Assert.Equal(RefreshOutcome.Rotated, rotated.Outcome);
    }

    private static async Task AssertNoLiveTokenAsync(Guid userId, Guid familyId)
    {
        var now = DateTimeOffset.UtcNow;
        await using var check = ScratchDb.NewContext();
        var live = await check.RefreshTokens.CountAsync(
            token => token.FamilyId == familyId
                     && token.RevokedAt == null
                     && token.ConsumedAt == null
                     && token.ExpiresAt > now,
            CancellationToken.None);
        Assert.Equal(0, live);
        Assert.False(
            await NewService(check).IsFamilyActiveAsync(userId, familyId, CancellationToken.None),
            "the family must be inactive once the logout has completed");
    }

    /// <summary>
    /// DEF-2, direction one: the rotation writes its replacement first and is still uncommitted when the logout arrives.
    /// The logout must wait for the family and then revoke the replacement too; it must also report the revoked session
    /// rather than a deadlock or a null.
    /// </summary>
    [ScratchFact]
    public async Task A_logout_that_runs_while_a_rotation_is_uncommitted_leaves_no_live_token()
    {
        var userId = await ScratchDb.SeedUserAsync("rtl3");

        IssuedRefreshToken start;
        await using (var seed = ScratchDb.NewContext())
            start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

        var now = DateTimeOffset.UtcNow;
        var replacementRaw = RefreshTokenService.GenerateRawToken();

        // The rotation's own transaction, held open across the logout: the replacement row is written but not committed
        // when the logout arrives, which is exactly what the race produces on its own.
        await using var rotating = ScratchDb.NewContext();
        await using var transaction = await rotating.Database.BeginTransactionAsync();
        rotating.RefreshTokens.Add(GHOST.Domain.Entities.RefreshToken.Issue(
            userId,
            start.FamilyId,
            RefreshTokenService.Hash(replacementRaw),
            now,
            TimeSpan.FromMinutes(15),
            start.ExpiresAtUtc));
        await rotating.SaveChangesAsync();

        // The logout starts while the replacement row is written but not committed. It cannot revoke the family before
        // that row exists, so the rotation is committed from here, not before the logout is awaited.
        var logout = Task.Run(async () =>
        {
            await using var loggingOut = ScratchDb.NewContext();
            return await NewService(loggingOut).RevokeFamilyByTokenAsync(
                start.RawValue, RefreshTokenService.LogoutReason, CancellationToken.None);
        });

        await Task.Delay(TimeSpan.FromMilliseconds(300));
        await transaction.CommitAsync();

        // The logout's own outcome is asserted, not just the family: a logout that threw is a different finding from a
        // rotation that left a token behind, and the log has to say which one happened.
        RevokedSession? revoked = null;
        Exception? thrown = null;
        try { revoked = await logout; }
        catch (Exception exception) { thrown = exception; }

        _output.WriteLine("logout: " + (thrown is null
            ? "returned " + (revoked is null ? "null (nothing revoked)" : "revoked family " + revoked.FamilyId)
            : "threw " + thrown.GetType().FullName + ": " + thrown.Message));
        Assert.True(thrown is null, "the logout itself failed: " + thrown);
        Assert.NotNull(revoked);
        Assert.Equal(start.FamilyId, revoked!.FamilyId);

        await AssertNoLiveTokenAsync(userId, start.FamilyId);

        // And the replacement itself is dead: presenting the token the rotation was handed cannot sign the device back in.
        await using var replay = ScratchDb.NewContext();
        var after = await NewService(replay).RotateAsync(replacementRaw, CancellationToken.None);
        _output.WriteLine("outcome after the logout: " + after.Outcome);
        Assert.NotEqual(RefreshOutcome.Rotated, after.Outcome);
        Assert.Null(after.Replacement);
    }

    /// <summary>
    /// DEF-2, direction two, the order that would have been dangerous if the rotation were free to write: the logout
    /// commits first, then the rotation presents the token it already read. It must not issue a replacement - the family
    /// is dead, and the grace window never resurrects a dead session.
    /// </summary>
    [ScratchFact]
    public async Task A_rotation_that_arrives_after_the_logout_committed_does_not_issue_a_replacement()
    {
        var userId = await ScratchDb.SeedUserAsync("rtl2");

        IssuedRefreshToken start;
        await using (var seed = ScratchDb.NewContext())
            start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

        await using (var logout = ScratchDb.NewContext())
        {
            var revoked = await NewService(logout).RevokeFamilyByTokenAsync(
                start.RawValue, RefreshTokenService.LogoutReason, CancellationToken.None);
            Assert.NotNull(revoked);
        }

        await using var replay = ScratchDb.NewContext();
        var after = await NewService(replay).RotateAsync(start.RawValue, CancellationToken.None);
        _output.WriteLine("outcome after the logout: " + after.Outcome);
        Assert.NotEqual(RefreshOutcome.Rotated, after.Outcome);
        Assert.Null(after.Replacement);

        await AssertNoLiveTokenAsync(userId, start.FamilyId);
    }

    /// <summary>
    /// The reason a family lock is not needed, pinned as a test. The rotation consumes its parent and inserts the
    /// replacement in one save, and that save updates the parent row guarded by its row version. So the order "rotation
    /// read first, logout commits, rotation writes" cannot happen: the logout's set-based UPDATE moves the row version,
    /// the rotation's save matches no row and throws DbUpdateConcurrencyException, and no replacement row is written.
    ///
    /// This test drives that exact order by hand - the rotation's read and its pending change, then the logout, then the
    /// rotation's save - because the window is otherwise a matter of timing.
    /// </summary>
    [ScratchFact]
    public async Task A_rotation_that_loses_the_parent_row_to_a_logout_never_writes_its_replacement()
    {
        var userId = await ScratchDb.SeedUserAsync("rtl4");

        IssuedRefreshToken start;
        await using (var seed = ScratchDb.NewContext())
            start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

        // The rotation: read the token and build the change it is about to save, without saving it yet.
        await using var rotating = ScratchDb.NewContext();
        var hash = RefreshTokenService.Hash(start.RawValue);
        var parent = await rotating.RefreshTokens.SingleAsync(t => t.TokenHash == hash);
        var replacement = GHOST.Domain.Entities.RefreshToken.Issue(
            userId,
            start.FamilyId,
            RefreshTokenService.Hash(RefreshTokenService.GenerateRawToken()),
            DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(15),
            start.ExpiresAtUtc);
        parent.MarkConsumed(replacement.Id, DateTimeOffset.UtcNow);
        rotating.RefreshTokens.Add(replacement);

        // The logout commits in between.
        await using (var logout = ScratchDb.NewContext())
            Assert.NotNull(await NewService(logout).RevokeFamilyByTokenAsync(
                start.RawValue, RefreshTokenService.LogoutReason, CancellationToken.None));

        // The rotation's save now loses: its UPDATE matches no row because the logout moved the row version.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => rotating.SaveChangesAsync());

        await using var check = ScratchDb.NewContext();
        Assert.False(await check.RefreshTokens.AnyAsync(t => t.Id == replacement.Id, CancellationToken.None));
        await AssertNoLiveTokenAsync(userId, start.FamilyId);
    }

    [ScratchFact]
    public async Task A_logout_racing_a_rotation_always_ends_with_the_family_revoked()
    {
        var failures = new ConcurrentBag<string>();

        for (var iteration = 1; iteration <= 10; iteration++)
        {
            var userId = await ScratchDb.SeedUserAsync("rtl");

            IssuedRefreshToken start;
            await using (var seed = ScratchDb.NewContext())
                start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task RotateAsync()
            {
                await using var db = ScratchDb.NewContext();
                var service = NewService(db);
                await gate.Task;
                try { await service.RotateAsync(start.RawValue, CancellationToken.None); }
                catch (Exception exception) { failures.Add("rotate " + iteration + ": " + exception.GetType().Name + ": " + exception.Message); }
            }

            async Task LogoutAsync()
            {
                await using var db = ScratchDb.NewContext();
                var service = NewService(db);
                await gate.Task;
                try { await service.RevokeFamilyByTokenAsync(start.RawValue, RefreshTokenService.LogoutReason, CancellationToken.None); }
                catch (Exception exception) { failures.Add("logout " + iteration + ": " + exception.GetType().Name + ": " + exception.Message); }
            }

            var tasks = new[] { RotateAsync(), LogoutAsync() };
            gate.SetResult();
            await Task.WhenAll(tasks);

            await using var check = ScratchDb.NewContext();
            var active = await NewService(check).IsFamilyActiveAsync(userId, start.FamilyId, CancellationToken.None);
            _output.WriteLine($"iteration {iteration}: family active after logout = {active}");
            Assert.False(active, $"iteration {iteration}: a logout that raced a rotation left the session alive");
        }

        // Under load this is where a deadlock victim shows up: as a thrown rotate or logout, named with its type and
        // message rather than scored as "the session survived".
        Assert.True(failures.IsEmpty, "a racing call threw: " + string.Join(" | ", failures));
    }

    [ScratchFact]
    public async Task A_token_consumed_before_the_window_is_still_a_replay_and_revokes_the_family()
    {
        var userId = await ScratchDb.SeedUserAsync("rtp");

        IssuedRefreshToken start;
        await using (var seed = ScratchDb.NewContext())
            start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

        await using (var rotate = ScratchDb.NewContext())
        {
            var rotated = await NewService(rotate).RotateAsync(start.RawValue, CancellationToken.None);
            Assert.Equal(RefreshOutcome.Rotated, rotated.Outcome);
        }

        // Move the consumption eleven seconds back: the same cookie is now an old token, not the same rotation.
        await using (var backdate = ScratchDb.NewContext())
        {
            var hash = RefreshTokenService.Hash(start.RawValue);
            var rows = await backdate.Database.ExecuteSqlRawAsync(
                "UPDATE RefreshTokens SET ConsumedAt = DATEADD(second, -11, SYSDATETIMEOFFSET()) WHERE TokenHash = {0}",
                hash);
            Assert.Equal(1, rows);
        }

        await using var replay = ScratchDb.NewContext();
        var service = NewService(replay);
        var result = await service.RotateAsync(start.RawValue, CancellationToken.None);

        _output.WriteLine("outcome after the window: " + result.Outcome);
        Assert.Equal(RefreshOutcome.ReplayDetected, result.Outcome);
        Assert.Null(result.Replacement);
        Assert.False(await service.IsFamilyActiveAsync(userId, start.FamilyId, CancellationToken.None));
    }
}
