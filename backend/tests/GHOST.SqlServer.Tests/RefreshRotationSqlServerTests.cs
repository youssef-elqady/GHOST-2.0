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
