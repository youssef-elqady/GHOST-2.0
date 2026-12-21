using System.Text.Json;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Sessions;

/// <summary>
/// Item 8 (owner, 21 Dec 2026). The play time and the running cost the staff screen shows, and the billable time the
/// server charges, on identical input: both sides read shared/session-usage-cases.json, so the two implementations are
/// compared against each other instead of each being tested only against itself. If they ever disagree, one of the two
/// tests fails.
/// The clock is moved so a session can start at the instant a case names; this collection runs alone.
/// </summary>
[Collection("clock")]
public sealed class SessionUsageFixtureTests : IDisposable
{
    public SessionUsageFixtureTests() => GhostClock.SetOffset(TimeSpan.Zero);

    public void Dispose() => GhostClock.SetOffset(TimeSpan.Zero);

    private static void ClockAt(DateTimeOffset instant) => GhostClock.SetOffset(instant - DateTimeOffset.UtcNow);

    private static JsonDocument LoadFixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "session-usage-cases.json");
        Assert.True(File.Exists(path), $"the shared case file is missing at {path}");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    /// <summary>
    /// Builds the case as a real session: it starts at the case's start instant, its pauses are the case's pauses.
    /// A pause with no end is a session still paused at "now".
    /// </summary>
    private static Session Build(JsonElement testCase)
    {
        var rate = testCase.GetProperty("rate").GetDecimal();
        var start = testCase.GetProperty("start").GetDateTimeOffset();

        ClockAt(start);
        var session = new Session(Guid.NewGuid(), Guid.NewGuid(), PlayType.Single, rate);

        var pauses = testCase.GetProperty("pauses").EnumerateArray().ToList();
        var openPause = pauses.FirstOrDefault(p => p.GetProperty("to").ValueKind == JsonValueKind.Null);
        if (openPause.ValueKind == JsonValueKind.Object)
        {
            ClockAt(openPause.GetProperty("from").GetDateTimeOffset());
            session.PauseActiveDevice();
        }
        else
        {
            foreach (var pause in pauses)
            {
                session.MarkPowerOutage(
                    pause.GetProperty("from").GetDateTimeOffset(),
                    pause.GetProperty("to").GetDateTimeOffset());
            }
        }

        GhostClock.SetOffset(TimeSpan.Zero);
        return session;
    }

    [Fact]
    public void The_server_bills_the_play_time_the_staff_screen_shows()
    {
        using var fixture = LoadFixture();
        var cases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToList();
        Assert.NotEmpty(cases);

        foreach (var testCase in cases)
        {
            var name = testCase.GetProperty("name").GetString();
            var session = Build(testCase);
            var now = testCase.GetProperty("now").GetDateTimeOffset();
            var expectedSeconds = testCase.GetProperty("expectedSeconds").GetInt64();
            var expectedCost = testCase.GetProperty("expectedCost").GetDecimal();

            var billable = session.GetTotalBillableDuration(now);
            Assert.True(
                Math.Abs(Math.Round(billable.TotalSeconds) - expectedSeconds) < 1,
                $"{name}: the server bills {billable.TotalSeconds} s of play, the shared case says {expectedSeconds} s");

            var amount = session.GetTotalAmount(now);
            Assert.True(
                amount == decimal.Round(expectedCost, 0, MidpointRounding.AwayFromZero),
                $"{name}: the server charges {amount}, the shared case says {expectedCost} at this rate");
        }
    }
}
