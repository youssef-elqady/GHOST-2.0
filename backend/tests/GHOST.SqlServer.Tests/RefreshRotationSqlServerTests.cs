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

    /// <summary>
    /// Takes the family lock by hand, exactly as RefreshTokenService does, so a test can hold a family open and decide
    /// who goes first. Returns the sp_getapplock return code: 0 granted, 1 granted after waiting, -1 timeout.
    /// </summary>
    private static async Task<int> TakeFamilyLockAsync(
        GHOST.Infrastructure.Persistence.GHOSTDbContext db,
        Guid familyId,
        int timeoutMilliseconds = 0)
        => await db.Database.SqlQueryRaw<int>(
            "DECLARE @r int; EXEC @r = sp_getapplock @Resource = {0}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = {1}; SELECT CAST(@r AS int) AS [Value]",
            RefreshTokenService.FamilyLockResource(familyId),
            timeoutMilliseconds).SingleAsync();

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

        // A deadlock or a lock timeout on the logout surfaces here as a thrown task, not as a surviving session.
        var revoked = await logout;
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
    /// DEF-2, direction two, and the direction that fails without the fix. Another writer already holds the family lock
    /// (a rotation in flight, which is what the fixed rotation does from its first read to its commit), the replacement
    /// row is committed while the logout is still waiting for that lock, and only then does the logout get in.
    ///
    /// Without the family lock the logout took no lock at all: it revoked the family before the replacement existed,
    /// reported success, and the replacement stayed live behind a logged-out device. This test fails there. With the
    /// lock, the logout's revoke can only run after the replacement is committed, so it revokes that row too.
    /// </summary>
    [ScratchFact]
    public async Task A_rotation_that_commits_while_the_logout_is_waiting_leaves_no_live_token()
    {
        var userId = await ScratchDb.SeedUserAsync("rtl2");

        IssuedRefreshToken start;
        await using (var seed = ScratchDb.NewContext())
            start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

        var replacementRaw = RefreshTokenService.GenerateRawToken();

        await using var inFlight = ScratchDb.NewContext();
        await using var inFlightTransaction = await inFlight.Database.BeginTransactionAsync();
        var code = await TakeFamilyLockAsync(inFlight, start.FamilyId);
        Assert.True(code is 0 or 1, "the test could not take the family lock, sp_getapplock returned " + code);

        var logout = Task.Run(async () =>
        {
            await using var loggingOut = ScratchDb.NewContext();
            return await NewService(loggingOut).RevokeFamilyByTokenAsync(
                start.RawValue, RefreshTokenService.LogoutReason, CancellationToken.None);
        });

        // Long enough for the logout to reach the family lock and wait there, so the order below is the one the race
        // produces rather than an accident of timing.
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        // The rotation commits its replacement while the logout is waiting: the row the revoke must not miss.
        await using (var rotating = ScratchDb.NewContext())
        {
            rotating.RefreshTokens.Add(GHOST.Domain.Entities.RefreshToken.Issue(
                userId,
                start.FamilyId,
                RefreshTokenService.Hash(replacementRaw),
                DateTimeOffset.UtcNow,
                TimeSpan.FromMinutes(15),
                start.ExpiresAtUtc));
            await rotating.SaveChangesAsync();
        }

        // Releasing the family lock lets the logout in: everything below is what it did after it got there.
        await inFlightTransaction.CommitAsync();

        var revoked = await logout;
        Assert.NotNull(revoked);
        Assert.Equal(start.FamilyId, revoked!.FamilyId);

        await AssertNoLiveTokenAsync(userId, start.FamilyId);

        await using var replay = ScratchDb.NewContext();
        var after = await NewService(replay).RotateAsync(replacementRaw, CancellationToken.None);
        _output.WriteLine("outcome after the logout: " + after.Outcome);
        Assert.NotEqual(RefreshOutcome.Rotated, after.Outcome);
        Assert.Null(after.Replacement);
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

        Assert.Empty(failures);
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
