using System.Collections.Concurrent;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Backup;
using GHOST.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GHOST.Tests.Operations;

// BackupHandler lets one backup run at a time for the whole process, so these classes must never run beside each other.
[CollectionDefinition("backup", DisableParallelization = true)]
public sealed class BackupCollection;

/// <summary>A clock the test moves by hand, including the timers Task.Delay(TimeSpan, TimeProvider) waits on.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _lock = new();
    private readonly List<ManualTimer> _timers = new();
    private DateTimeOffset _now;

    public ManualTimeProvider(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        _now = now;
        LocalTimeZone = zone ?? TimeZoneInfo.Utc;
    }

    public override TimeZoneInfo LocalTimeZone { get; }

    internal int TimerCount { get { lock (_lock) return _timers.Count; } }

    /// <summary>
    /// The host starts the background service on its own thread, so a test waits until the service has actually registered
    /// its wait before moving the clock. Without this the service could read the clock after it moved.
    /// </summary>
    public async Task WaitForTimersAsync(int count, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (DateTime.UtcNow < deadline)
        {
            if (TimerCount >= count) return;
            await Task.Delay(5);
        }

        throw new TimeoutException($"The service never registered its wait (timers={TimerCount}, expected {count}).");
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock) return _now;
    }

    public void Advance(TimeSpan by)
    {
        List<ManualTimer> due;
        lock (_lock)
        {
            _now += by;
            due = _timers.Where(t => t.DueAt is { } at && at <= _now).ToList();
            foreach (var timer in due) _timers.Remove(timer);
        }

        foreach (var timer in due) timer.Fire();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state, dueTime, period);
        lock (_lock)
        {
            if (timer.DueAt is not null) _timers.Add(timer);
        }

        return timer;
    }

    internal void Readd(ManualTimer timer)
    {
        lock (_lock)
        {
            if (!_timers.Contains(timer) && timer.DueAt is not null) _timers.Add(timer);
        }
    }

    internal void Remove(ManualTimer timer)
    {
        lock (_lock) _timers.Remove(timer);
    }

    internal sealed class ManualTimer : ITimer
    {
        private readonly ManualTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private bool _disposed;

        internal ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
            Set(dueTime, period);
        }

        internal DateTimeOffset? DueAt { get; private set; }

        internal void Fire()
        {
            if (_disposed) return;
            if (Period == Timeout.InfiniteTimeSpan)
                DueAt = null;
            else
            {
                DueAt = _owner.GetUtcNow() + Period;
                _owner.Readd(this);
            }

            _callback(_state);
        }

        private TimeSpan Period { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (_disposed) return false;
            Set(dueTime, period);
            _owner.Readd(this);
            return true;
        }

        public void Dispose()
        {
            _disposed = true;
            DueAt = null;
            _owner.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        private void Set(TimeSpan dueTime, TimeSpan period)
        {
            Period = period;
            DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _owner.GetUtcNow() + dueTime;
        }
    }
}

internal sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

/// <summary>Keeps every log line so a test can assert that a failure was reported, not swallowed.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
        => _entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
}

internal sealed class FakeBackupRepository : IBackupRepository
{
    private readonly object _lock = new();
    private readonly List<BackupRecord> _records = new();

    /// <summary>When true, saving a backup record fails: the one thing a backup cannot survive.</summary>
    public bool ThrowOnAdd { get; set; }

    public IReadOnlyList<BackupRecord> Snapshot()
    {
        lock (_lock) return _records.ToArray();
    }

    public Task AddAsync(BackupRecord record, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAdd) throw new InvalidOperationException("the backup record could not be saved");
        lock (_lock) _records.Add(record);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<BackupRecord>> ListAsync(int take, CancellationToken cancellationToken = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<BackupRecord>>(
                _records.OrderByDescending(r => r.CreatedAt).Take(take).ToArray());
    }

    public Task<IReadOnlyList<BackupRecord>> ListLiveAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<BackupRecord>>(_records
                .Where(r => r.Status == BackupStatus.Succeeded && r.PrunedAt is null)
                .OrderByDescending(r => r.CreatedAt).ToArray());
    }
}

/// <summary>Records what the handler asked the database and the disk to do. Optionally writes real files.</summary>
internal sealed class FakeBackupGateway : IDatabaseBackupGateway
{
    private readonly object _lock = new();
    private readonly List<string> _backups = new();
    private readonly List<string> _verified = new();
    private readonly List<string> _copied = new();
    private readonly List<string> _deleted = new();

    /// <summary>When true, a backup writes a real file so a test can prove the file is gone afterwards.</summary>
    public bool WriteRealFiles { get; set; }

    public Func<string, Task<BackupFileResult>>? OnBackup { get; set; }

    public Func<string, Task>? OnVerify { get; set; }

    public Func<string, string, int, Task<string?>>? OnCopy { get; set; }

    public IReadOnlyList<string> Backups { get { lock (_lock) return _backups.ToArray(); } }

    public IReadOnlyList<string> Verified { get { lock (_lock) return _verified.ToArray(); } }

    public IReadOnlyList<string> Copied { get { lock (_lock) return _copied.ToArray(); } }

    public IReadOnlyList<string> Deleted { get { lock (_lock) return _deleted.ToArray(); } }

    public Task<BackupFileResult> BackupAsync(string filePath, CancellationToken cancellationToken = default)
    {
        lock (_lock) _backups.Add(filePath);
        if (WriteRealFiles)
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(filePath, "backup");
        }

        return OnBackup is null
            ? Task.FromResult(new BackupFileResult(WriteRealFiles && File.Exists(filePath) ? new FileInfo(filePath).Length : 2048))
            : OnBackup(filePath);
    }

    public Task VerifyAsync(string filePath, CancellationToken cancellationToken = default)
    {
        lock (_lock) _verified.Add(filePath);
        return OnVerify is null ? Task.CompletedTask : OnVerify(filePath);
    }

    public Task<string?> CopyToExternalAsync(string filePath, string externalDirectory, int keep,
        CancellationToken cancellationToken = default)
    {
        lock (_lock) _copied.Add(filePath);
        return OnCopy is null ? Task.FromResult<string?>(null) : OnCopy(filePath, externalDirectory, keep);
    }

    public bool TryDelete(string filePath)
    {
        lock (_lock) _deleted.Add(filePath);
        try
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Waits until the given number of backups have been asked for, so a test never races the background work.</summary>
    public async Task WaitForBackupsAsync(int count, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (DateTime.UtcNow < deadline)
        {
            if (Backups.Count >= count) return;
            await Task.Delay(10);
        }

        throw new TimeoutException($"Expected {count} backup(s), saw {Backups.Count}.");
    }

    public static async Task WaitForAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }

        throw new TimeoutException("The expected state did not arrive.");
    }
}

internal sealed class FakeUnitOfWork : IUnitOfWork
{
    private int _saves;

    public int Saves => Volatile.Read(ref _saves);

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _saves);
        return Task.FromResult(1);
    }
}

internal sealed class FakeAuditTrail : IAuditTrail
{
    private readonly ConcurrentQueue<string> _actions = new();

    public IReadOnlyList<string> Actions => _actions.ToArray();

    public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null)
        => _actions.Enqueue(action);
}

internal sealed class FakeSystemAuditTrail : ISystemAuditTrail
{
    private readonly ConcurrentQueue<string> _actions = new();

    public IReadOnlyList<string> Actions => _actions.ToArray();

    public void Record(string action, string entityType, string entityId, string? newValuesJson = null)
        => _actions.Enqueue(action);
}

internal sealed class FakeDriveGuard : IExternalDriveGuard
{
    /// <summary>When set, the drive check refuses the copy with this reason.</summary>
    public string? Reason { get; set; }

    public string? Check(string externalDirectory, string? markerPath, string? expectedDriveId, string? backupDirectory = null) => Reason;
}

internal sealed class ThrowingScopeFactory : IServiceScopeFactory
{
    public IServiceScope CreateScope() => throw new InvalidOperationException("The service provider is not available.");
}

internal static class BackupScope
{
    /// <summary>One scope that resolves the given handler, exactly like the host resolving it per backup.</summary>
    public static IServiceScopeFactory For(BackupHandler handler)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => handler);
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }
}
