using GHOST.Application.Sessions;
using GHOST.API.Outage;

namespace GHOST.API.TimedSessions;

public sealed class TimedSessionOptions
{
    public const string SectionName = "TimedSessions";

    /// <summary>How often the close sweep looks for sessions whose chosen time has run out.</summary>
    public int SweepSeconds { get; set; } = 15;
}

/// <summary>
/// Closes timed sessions the moment their chosen time runs out, so a device never keeps running past the time the
/// customer asked for (owner, 5 Dec 2026). A session is closed at its exact end time, never later: the sweep only
/// decides when the close is written, the end time comes from the session itself.
/// Errors are logged and retried on the next sweep; they never stop the host.
/// </summary>
public sealed class TimedSessionCloseService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimedSessionOptions _options;
    private readonly TimeProvider _time;
    private readonly OutageRecoveryGate _gate;
    private readonly ILogger<TimedSessionCloseService> _logger;

    public TimedSessionCloseService(
        IServiceScopeFactory scopes,
        Microsoft.Extensions.Options.IOptions<TimedSessionOptions> options,
        TimeProvider time,
        OutageRecoveryGate gate,
        ILogger<TimedSessionCloseService> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _time = time;
        _gate = gate;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var period = TimeSpan.FromSeconds(Math.Clamp(_options.SweepSeconds, 5, 120));
        using var timer = new PeriodicTimer(period);
        await WaitForOutageRecoveryAsync(stoppingToken);
        do
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var handler = scope.ServiceProvider.GetRequiredService<AutoCloseTimedSessionsHandler>();
                var result = await handler.HandleAsync(_time.GetUtcNow(), stoppingToken);
                if (result.Closed > 0)
                    _logger.LogInformation("Closed {Closed} timed session(s) at their time limit.", result.Closed);
                if (result.WaitingForShift > 0)
                    _logger.LogWarning(
                        "{Count} timed session(s) reached their time limit with no open shift; they stay active until a shift opens.",
                        result.WaitingForShift);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Closing timed sessions failed; the next sweep retries.");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    /// <summary>
    /// Item 8 (owner, 21 Dec 2026): the first look waits for the start-up outage recovery to settle. Otherwise both
    /// services could close the same session and whichever saved last decided the bill. Bounded, so a recovery that
    /// never finishes can never stop the sweep.
    /// </summary>
    private async Task WaitForOutageRecoveryAsync(CancellationToken stoppingToken)
    {
        if (_gate.Finished.IsCompleted)
            return;

        try
        {
            var finished = await Task.WhenAny(_gate.Finished, Task.Delay(OutageRecoveryGate.Timeout, stoppingToken));
            if (finished != _gate.Finished)
                _logger.LogWarning(
                    "Outage recovery did not finish within {Seconds} seconds; timed sessions are closed without waiting for it.",
                    (int)OutageRecoveryGate.Timeout.TotalSeconds);
        }
        catch (OperationCanceledException)
        {
            // Host is stopping; nothing to close.
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
