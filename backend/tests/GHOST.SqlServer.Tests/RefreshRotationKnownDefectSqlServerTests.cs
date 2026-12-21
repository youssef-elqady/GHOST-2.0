using GHOST.API.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// DEF-2, from the owner's acceptance review, 21 Dec 2026. The gating class asserts that the family is dead after a
/// logout and a rotation run together, but it never asserts that the logout itself succeeded: a thrown logout goes into
/// a bag nobody reads, so a logout killed by a deadlock is scored as "the session survived". That is a different
/// finding, and it decides which fix is the right one.
///
/// The class name carries KnownDefect on purpose. The gate's filter excludes it (sqlserver-integration-tests.yml, the
/// integration step keeps "FullyQualifiedName!~KnownDefect"), and a separate non-gating step runs it so the result is on
/// the record without pretending the question is closed. The repo also refuses a skipped SQL test outright, which is
/// why this is a separate class and not a Skip attribute.
///
/// How it closes: when the ruling on DEF-2 lands and the fix is in, delete "KnownDefect" from this class name so the
/// test joins the gate. Until then its outcome is information, not a gate.
/// </summary>
public sealed class RefreshRotationKnownDefectSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static RefreshTokenService NewService(GHOST.Infrastructure.Persistence.GHOSTDbContext db) =>
        new(db, Options.Create(new RefreshTokenOptions()), TimeProvider.System);

    [ScratchFact]
    public async Task A_logout_that_runs_while_a_rotation_is_uncommitted_leaves_no_live_token()
    {
        var userId = await ScratchDb.SeedUserAsync("rtl3");

        IssuedRefreshToken start;
        await using (var seed = ScratchDb.NewContext())
            start = await NewService(seed).StartFamilyAsync(userId, CancellationToken.None);

        var now = DateTimeOffset.UtcNow;

        // The rotation's own transaction, held open across the logout: the replacement row is written but not committed
        // when the logout scans the family, which is the interleaving the race produces on its own.
        await using var rotating = ScratchDb.NewContext();
        await using var transaction = await rotating.Database.BeginTransactionAsync();
        rotating.RefreshTokens.Add(GHOST.Domain.Entities.RefreshToken.Issue(
            userId,
            start.FamilyId,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Guid.NewGuid().ToByteArray())),
            now,
            TimeSpan.FromMinutes(15),
            start.ExpiresAtUtc));
        await rotating.SaveChangesAsync();

        // The logout starts while the replacement row is written but not committed. Under read committed its revoke
        // waits on that row, so the rotation is committed from here rather than before the logout is awaited: awaiting
        // first would hold both sides forever.
        var logout = Task.Run(async () =>
        {
            await using var loggingOut = ScratchDb.NewContext();
            return await NewService(loggingOut).RevokeFamilyByTokenAsync(
                start.RawValue, RefreshTokenService.LogoutReason, CancellationToken.None);
        });

        await Task.Delay(TimeSpan.FromMilliseconds(200));
        await transaction.CommitAsync();

        // A deadlock or a lock timeout on the logout surfaces here as a thrown task, which is the other way the gating
        // test can fail while saying the session survived.
        var revoked = await logout;
        Assert.NotNull(revoked);

        await using var check = ScratchDb.NewContext();
        Assert.False(
            await NewService(check).IsFamilyActiveAsync(userId, start.FamilyId, CancellationToken.None),
            "a logout that ran while a rotation was uncommitted left the rotated session alive");
    }
}
