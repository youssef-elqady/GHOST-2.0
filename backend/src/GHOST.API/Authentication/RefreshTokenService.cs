using Microsoft.AspNetCore.WebUtilities;
using System.Security.Cryptography;
using System.Text;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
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
            if (current is System.Data.Common.DbException { IsTransient: true })
                return true;

            // 1205 is the deadlock victim. SqlException does not flag it as transient, so it has to be named: a deadlock
            // that kills a logout leaves the session alive, and that is the one outcome this path must not accept.
            if (current is Microsoft.Data.SqlClient.SqlException { Number: 1205 })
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
    /// Revokes the family of the presented token. Idempotent; null when unknown.
    ///
    /// The rotation has always retried a transient failure and this path never did (DEF-2). A logout killed by a
    /// deadlock or a dropped connection leaves the session alive while the caller is told it is over, so the revoke now
    /// runs the whole operation once more - the attempt that failed committed nothing. No lock is taken: a rotation and
    /// this revoke cannot interleave into a surviving replacement, because the rotation consumes its parent and inserts
    /// the replacement in one save guarded by the parent's row version (docs/design/REFRESH-LOGOUT-DEF-2-AR.md).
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
            // Nothing from the failed attempt was committed, so repeating it cannot revoke twice or half-revoke.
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
        var token = await _dbContext.RefreshTokens
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TokenHash == hash, cancellationToken);

        if (token is null)
            return null;

        await RevokeFamilyInternalAsync(
            token.FamilyId, reason, _timeProvider.GetUtcNow(), cancellationToken);

        return new RevokedSession(token.UserId, token.FamilyId);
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
