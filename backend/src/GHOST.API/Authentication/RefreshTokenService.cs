using Microsoft.AspNetCore.WebUtilities;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GHOST.Application.Common.Exceptions;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace GHOST.API.Authentication;

public enum RefreshOutcome
{
    Rotated,
    Rejected,
    ReplayDetected,

    /// <summary>
    /// The same rotation arrived so many times at once that this request lost every collapse attempt. Nothing is
    /// revoked and nothing is lost: the caller keeps its cookie and retries. Never a session loss, never a family revoke.
    /// </summary>
    Busy
}

public sealed record IssuedRefreshToken(
    string RawValue,
    Guid FamilyId,
    DateTimeOffset ExpiresAtUtc);

public sealed record RefreshResult(
    RefreshOutcome Outcome,
    Guid? UserId,
    Guid? FamilyId,
    IssuedRefreshToken? Replacement);

public sealed record RevokedSession(Guid UserId, Guid FamilyId);

/// <summary>
/// Issues, rotates and revokes refresh tokens. Raw tokens are never persisted; only their
/// SHA-256 hash is stored. Reuse of a consumed or revoked token revokes the entire family.
/// </summary>
public sealed class RefreshTokenService
{
    public const string ReplayReason = "replay_detected";

    /// <summary>
    /// How long a refresh token that was just consumed still counts as "the same rotation" instead of a replay.
    /// One page refreshes itself and is navigated at the same time, so two requests can carry the same cookie: the
    /// first consumes it and the second arrives a moment later. Without this window the second one looked like a stolen
    /// token and revoked every session of that user. Ten seconds, deliberately not configurable, so it can never be
    /// widened into a hole a replayed token could walk through.
    /// </summary>
    public static readonly TimeSpan ReplayGraceWindow = TimeSpan.FromSeconds(10);

    /// <summary>How many times a grace request collapses the family's live token before it tells the caller to retry.</summary>
    private const int GraceSiblingAttempts = 2;

    /// <summary>
    /// 10 seconds, the same figure as the idempotency key lock and the treasury pool lock: a request that cannot enter
    /// the family within it is told to retry, and never queues behind another writer of that family forever.
    /// </summary>
    public const int FamilyLockTimeoutMilliseconds = 10_000;

    /// <summary>
    /// The name of the application lock that serialises every writer of one session family. Rotation and the logout /
    /// revoke path both take it as an exclusive lock owned by their transaction, before they read the family's rows for a
    /// decision, and hold it until that transaction's COMMIT or ROLLBACK - there is no release call, exactly like the
    /// treasury pool lock.
    ///
    /// Why it is needed: the revoke is one set-based UPDATE over the family's unrevoked rows. A rotation that read the
    /// family before that UPDATE ran and wrote its replacement after the UPDATE had finished leaves a live token behind a
    /// logged-out device, because the UPDATE never saw the row that did not exist yet. The lock removes the interleaving:
    /// the second writer's read happens after the first writer's commit.
    ///
    /// Lock order: this lock is the only lock an auth path takes, and no money or stock path takes it, so it sits outside
    /// the money order (key, treasury, shift, products) rather than in it - there is no path that holds a money lock and
    /// then asks for a family lock, or the other way round.
    /// </summary>
    public static string FamilyLockResource(Guid familyId) => "ghost:refresh:family:" + familyId.ToString("N");
    public const string LogoutReason = "logout";
    public const string SessionsRevokedReason = "sessions_revoked";

    private readonly GHOSTDbContext _dbContext;
    private readonly RefreshTokenOptions _options;
    private readonly TimeProvider _timeProvider;

    public RefreshTokenService(
        GHOSTDbContext dbContext,
        IOptions<RefreshTokenOptions> options,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    public static string GenerateRawToken() =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string rawToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(rawToken);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
    }

    public async Task<IssuedRefreshToken> StartFamilyAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var familyId = Guid.NewGuid();
        var familyExpiresAt = now.AddDays(_options.AbsoluteLifetimeDays);

        var (entity, raw) = CreateToken(userId, familyId, now, familyExpiresAt);
        _dbContext.RefreshTokens.Add(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new IssuedRefreshToken(raw, familyId, entity.ExpiresAt);
    }

    public async Task<RefreshResult> RotateAsync(
        string? rawToken,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RotateOnceAsync(rawToken, cancellationToken);
        }
        catch (Exception exception) when (IsTransientFailure(exception))
        {
            // A deadlock or a dropped connection is not an answer to the caller: this request never read the row as
            // consumed, so run the whole rotation once more. The retry either rotates, or finds the token consumed by
            // the request that won and takes the grace path. It cannot hand two siblings to one caller: the sibling of
            // the first attempt was never returned to anyone.
            _dbContext.ChangeTracker.Clear();
            return await RotateOnceAsync(rawToken, cancellationToken);
        }
    }

    private static bool IsTransientFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            // sp_getapplock -3 (chosen as a deadlock victim) is raised as this type, not as a DbException: the family
            // lock request is the one place in the auth path that can lose a deadlock, and losing it means nothing was
            // read for a decision and nothing was written, so a second attempt is safe.
            if (current is RetryableDeadlockException)
                return true;

            if (current is System.Data.Common.DbException { IsTransient: true })
                return true;
        }

        return false;
    }

    private async Task<RefreshResult> RotateOnceAsync(
        string? rawToken,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || rawToken.Length > 128)
            return new RefreshResult(RefreshOutcome.Rejected, null, null, null);

        var hash = Hash(rawToken);
        var now = _timeProvider.GetUtcNow();

        // Read committed, not serializable: under serializable both refreshes take a shared range lock on the token
        // row and then both try to update it, which SQL Server settles as a deadlock and one caller gets an exception
        // instead of a token (SQL Server CI run 47779028479). The row version on RefreshToken already stops two
        // descendants from being valid: the loser's UPDATE matches no row, DbUpdateConcurrencyException is thrown and
        // the branch below re-reads and takes the grace path.
        await using var transaction = _dbContext.Database.IsRelational()
            ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;

        // The token names its family, and the family is what the lock is taken on. This read only resolves that name: it
        // happens before the lock, so its answer is never used to decide anything (the decision below re-reads the token
        // from inside the lock).
        var located = await _dbContext.RefreshTokens
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TokenHash == hash, cancellationToken);

        if (located is null)
            return new RefreshResult(RefreshOutcome.Rejected, null, null, null);

        if (transaction is not null)
        {
            if (!await TryTakeFamilyLockAsync(located.FamilyId, cancellationToken))
            {
                // Nothing was read for a decision and nothing was written: the caller keeps its cookie and retries.
                return new RefreshResult(RefreshOutcome.Busy, located.UserId, located.FamilyId, null);
            }

            // Drop the pre-lock read so the token below is read again, from inside the family lock.
            _dbContext.ChangeTracker.Clear();
        }

        var token = await _dbContext.RefreshTokens
            .SingleOrDefaultAsync(item => item.TokenHash == hash, cancellationToken);

        if (token is null)
            return new RefreshResult(RefreshOutcome.Rejected, null, null, null);

        if (token.IsConsumed || token.IsRevoked)
        {
            // A token consumed seconds ago is the same rotation arriving twice, not a replay: hand the caller a live
            // token of the same family and leave the family alone (see ReplayGraceWindow).
            var sibling = await IssueSiblingWithinGraceAsync(token, now, cancellationToken);
            if (sibling is not null)
            {
                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);

                return sibling;
            }

            await RevokeFamilyInternalAsync(token.FamilyId, ReplayReason, now, cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);

            return new RefreshResult(
                RefreshOutcome.ReplayDetected, token.UserId, token.FamilyId, null);
        }

        if (token.IsExpired(now) || now >= token.FamilyExpiresAt)
            return new RefreshResult(RefreshOutcome.Rejected, token.UserId, token.FamilyId, null);

        var (replacement, raw) = CreateToken(
            token.UserId, token.FamilyId, now, token.FamilyExpiresAt);

        token.MarkConsumed(replacement.Id, now);
        _dbContext.RefreshTokens.Add(replacement);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another request consumed or revoked this token first. Two descendants must
            // never be valid, so treat the loser as a replay and revoke the whole family.
            if (transaction is not null)
                await transaction.RollbackAsync(cancellationToken);

            _dbContext.ChangeTracker.Clear();

            // The loser of the race re-reads the token: if the winner consumed it moments ago, this is the same
            // rotation arriving twice and both callers get a live token. Only an older token is a replay.
            var raced = await _dbContext.RefreshTokens
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.TokenHash == hash, cancellationToken);
            var siblingAfterRace = raced is null
                ? null
                : await IssueSiblingWithinGraceAsync(raced, now, cancellationToken);
            if (siblingAfterRace is not null)
                return siblingAfterRace;

            await RevokeFamilyInternalAsync(token.FamilyId, ReplayReason, now, cancellationToken);

            return new RefreshResult(
                RefreshOutcome.ReplayDetected, token.UserId, token.FamilyId, null);
        }

        return new RefreshResult(
            RefreshOutcome.Rotated,
            token.UserId,
            token.FamilyId,
            new IssuedRefreshToken(raw, token.FamilyId, replacement.ExpiresAt));
    }

    /// <summary>
    /// The same rotation, arriving a second time: issues another live token in the same family and returns Rotated.
    /// Null when the presented token was not consumed inside the grace window, or when the family is no longer alive
    /// (logout, password change or an earlier replay killed it) - a grace window never resurrects a dead session.
    /// </summary>
    private async Task<RefreshResult?> IssueSiblingWithinGraceAsync(
        RefreshToken token,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (token.IsRevoked || token.ConsumedAt is not { } consumedAt)
            return null;

        if (now - consumedAt > ReplayGraceWindow || now >= token.FamilyExpiresAt)
            return null;

        for (var attempt = 1; ; attempt++)
        {
            var live = await _dbContext.RefreshTokens
                .Where(item => item.FamilyId == token.FamilyId
                               && item.RevokedAt == null
                               && item.ConsumedAt == null
                               && item.ExpiresAt > now)
                .ToListAsync(cancellationToken);
            if (live.Count == 0)
            {
                // Deliberate, and it is not a bug to "fix" into a Busy: a sibling is inserted in the same transaction
                // that consumes its parent, so whoever reads a consumed token also sees its replacement committed.
                // An empty live set therefore means the family was revoked (logout, password change, a replay) or has
                // expired, and the caller must end the session rather than retry.
                return null;
            }

            var (sibling, raw) = CreateToken(token.UserId, token.FamilyId, now, token.FamilyExpiresAt);
            // The sibling becomes the family's only live token: the one the first request was handed a moment ago is
            // consumed here. Two refreshes of the same cookie are one rotation arriving twice, so they must not leave
            // two live chains behind, each able to rotate on its own (owner, 7 Dec 2026: "no token branches").
            foreach (var alive in live)
                alive.MarkConsumed(sibling.Id, now);
            _dbContext.RefreshTokens.Add(sibling);

            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
                return new RefreshResult(
                    RefreshOutcome.Rotated,
                    token.UserId,
                    token.FamilyId,
                    new IssuedRefreshToken(raw, token.FamilyId, sibling.ExpiresAt));
            }
            catch (DbUpdateConcurrencyException) when (attempt < GraceSiblingAttempts)
            {
                // Another grace request collapsed the same live token first. Re-read the family and collapse again.
                _dbContext.ChangeTracker.Clear();
            }
            catch (DbUpdateConcurrencyException)
            {
                // Every attempt lost the race. This is a collision, not a dead session: revoking here would turn a
                // collision into a session loss, so the caller is told to retry and the family is left alone.
                _dbContext.ChangeTracker.Clear();
                return new RefreshResult(RefreshOutcome.Busy, token.UserId, token.FamilyId, null);
            }
        }
    }

    /// <summary>
    /// Revokes the family of the presented token. Idempotent; null when unknown. Takes the family lock, so a rotation
    /// that is in flight either finishes before this revoke reads anything or waits until this revoke has committed.
    /// </summary>
    public async Task<RevokedSession?> RevokeFamilyByTokenAsync(
        string? rawToken,
        string reason,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || rawToken.Length > 128)
            return null;

        try
        {
            return await RevokeFamilyOnceAsync(rawToken, reason, cancellationToken);
        }
        catch (Exception exception) when (IsTransientFailure(exception))
        {
            // A deadlock or a dropped connection is not an answer to a logout: this attempt never reported the family
            // revoked, so run the whole revoke once more. Nothing was committed by the attempt that failed.
            _dbContext.ChangeTracker.Clear();
            return await RevokeFamilyOnceAsync(rawToken, reason, cancellationToken);
        }
    }

    private async Task<RevokedSession?> RevokeFamilyOnceAsync(
        string rawToken,
        string reason,
        CancellationToken cancellationToken)
    {
        var hash = Hash(rawToken);
        var now = _timeProvider.GetUtcNow();

        await using var transaction = _dbContext.Database.IsRelational()
            ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;

        // Resolves the family the lock is taken on; the revoke below is set-based and re-reads the family itself.
        var located = await _dbContext.RefreshTokens
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TokenHash == hash, cancellationToken);

        if (located is null)
            return null;

        if (transaction is not null && !await TryTakeFamilyLockAsync(located.FamilyId, cancellationToken))
        {
            // A logout that cannot enter the family must never report success while the session is still alive: the
            // caller sees a failure and can ask again, instead of a cookie cleared over a live family.
            throw new InvalidOperationException(
                $"The session family lock was not granted within {FamilyLockTimeoutMilliseconds} ms, so nothing was revoked. The logout must not be reported as done.");
        }

        await RevokeFamilyInternalAsync(located.FamilyId, reason, now, cancellationToken);

        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);

        return new RevokedSession(located.UserId, located.FamilyId);
    }

    /// <summary>
    /// Takes the family lock for this context's transaction. False when the lock was not granted in time (nothing was
    /// read for a decision and nothing was written). Every sp_getapplock return code is handled explicitly; -3 is a
    /// return code, not a SqlException, and becomes the retryable signal the money paths use.
    /// </summary>
    private async Task<bool> TryTakeFamilyLockAsync(Guid familyId, CancellationToken cancellationToken)
    {
        var connection = _dbContext.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.Transaction = _dbContext.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText =
            "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @timeout; SELECT @r;";

        var resource = command.CreateParameter();
        resource.ParameterName = "@resource";
        resource.Value = FamilyLockResource(familyId);
        command.Parameters.Add(resource);

        var timeout = command.CreateParameter();
        timeout.ParameterName = "@timeout";
        timeout.Value = FamilyLockTimeoutMilliseconds;
        command.Parameters.Add(timeout);

        var scalar = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(scalar, CultureInfo.InvariantCulture) switch
        {
            0 or 1 => true,   // granted now / granted after waiting
            -1 => false,      // timeout: the caller refuses or retries, and nothing was written
            -3 => throw new RetryableDeadlockException("The session family lock request was chosen as a deadlock victim (sp_getapplock -3)."),
            -2 => throw new OperationCanceledException("The session family lock request was canceled (sp_getapplock -2)."),
            var code => throw new InvalidOperationException($"sp_getapplock failed with code {code}.")
        };
    }

    /// <summary>Revokes every session of a user (password change, reset, account disable).</summary>
    public async Task<int> RevokeAllForUserAsync(
        Guid userId,
        string reason,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        // One set-based UPDATE, not a load-revoke-save: a rotation that commits between the read and the save moves a
        // row version, the tracked save would match no row, and the whole revoke would roll back and leave the session
        // alive (logout, password change and user disable all come through here). RefreshTokens carries no append-only
        // trigger, no audit hook and no SaveChanges interceptor, so nothing is bypassed by not loading the rows.
        if (_dbContext.Database.IsRelational())
        {
            return await _dbContext.RefreshTokens
                .Where(item => item.UserId == userId && item.RevokedAt == null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(item => item.RevokedAt, now)
                        .SetProperty(item => item.RevocationReason, Reason(reason)),
                    cancellationToken);
        }

        // The in-memory provider the unit tests use has no ExecuteUpdate, so the tracked shape stays for it only.
        // Production is SQL Server and takes the branch above, which the SQL Server tests cover.
        var tokens = await _dbContext.RefreshTokens
            .Where(item => item.UserId == userId && item.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var token in tokens)
            token.Revoke(Reason(reason), now);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return tokens.Count;
    }

    /// <summary>
    /// True while the family has a live, unrevoked, unconsumed token inside its absolute lifetime.
    /// Used to reject access tokens whose session was logged out or revoked.
    /// </summary>
    public Task<bool> IsFamilyActiveAsync(
        Guid userId,
        Guid familyId,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        return _dbContext.RefreshTokens.AnyAsync(
            item => item.FamilyId == familyId
                && item.UserId == userId
                && item.RevokedAt == null
                && item.ConsumedAt == null
                && item.ExpiresAt > now
                && item.FamilyExpiresAt > now,
            cancellationToken);
    }

    private async Task RevokeFamilyInternalAsync(
        Guid familyId,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Same reason as RevokeAllForUserAsync: a set-based UPDATE cannot lose to a rotation that commits in between,
        // so a replay always ends with the family revoked instead of an exception and a surviving session.
        if (_dbContext.Database.IsRelational())
        {
            await _dbContext.RefreshTokens
                .Where(item => item.FamilyId == familyId && item.RevokedAt == null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(item => item.RevokedAt, now)
                        .SetProperty(item => item.RevocationReason, Reason(reason)),
                    cancellationToken);
            return;
        }

        var tokens = await _dbContext.RefreshTokens
            .Where(item => item.FamilyId == familyId && item.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var token in tokens)
            token.Revoke(Reason(reason), now);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string Reason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A revocation reason is required.", nameof(reason));

        return reason.Trim();
    }

    private (RefreshToken Entity, string Raw) CreateToken(
        Guid userId,
        Guid familyId,
        DateTimeOffset now,
        DateTimeOffset familyExpiresAt)
    {
        var raw = GenerateRawToken();
        var entity = RefreshToken.Issue(
            userId,
            familyId,
            Hash(raw),
            now,
            TimeSpan.FromDays(_options.SlidingLifetimeDays),
            familyExpiresAt);

        return (entity, raw);
    }
}
