using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Sessions;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests;

public sealed class MovieSessionTests
{
    private static Device Room(string name, decimal play, decimal? movie, decimal? special = null)
    {
        var d = new Device(name, "Room");
        d.SetRate(PlayType.Single, play);
        if (special is { } sp) d.Rates.First(r => r.PlayType == PlayType.Single).SetSpecialHourlyRate(sp);
        if (movie is { } m) d.SetRate(PlayType.Movie, m);
        return d;
    }

    [Fact]
    public async Task ChangePlayType_SameDevice_EndsSegmentAndStartsMovieSegmentAtMovieRate()
    {
        var device = Room("R1", 100m, 60m);
        device.MarkAsRunning(PlayType.Single);
        var session = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 100m);
        var uow = new Uow();
        var handler = new ChangePlayTypeHandler(new Repo(session, device), uow);

        var result = await handler.HandleAsync(new ChangePlayTypeCommand(session.Id, PlayType.Movie));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2, session.Segments.Count);
        Assert.False(session.Segments.First().IsActive);
        Assert.Equal(PlayType.Movie, session.GetActiveSegment()!.PlayType);
        Assert.Equal(60m, session.GetActiveSegment()!.AppliedHourlyRate);
        Assert.Equal(device.Id, session.GetActiveSegment()!.DeviceId);
        Assert.Equal(1, uow.Saves);
    }

    [Fact]
    public async Task ChangePlayType_DeviceWithoutMovieRate_IsRefusedAndNothingSaved()
    {
        var device = Room("R1", 100m, null);
        device.MarkAsRunning(PlayType.Single);
        var session = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 100m);
        var uow = new Uow();

        var result = await new ChangePlayTypeHandler(new Repo(session, device), uow)
            .HandleAsync(new ChangePlayTypeCommand(session.Id, PlayType.Movie));

        Assert.False(result.IsSuccess);
        Assert.Contains("No rate is configured", result.Error);
        Assert.Single(session.Segments);
        Assert.Equal(0, uow.Saves);
    }

    [Fact]
    public async Task ChangePlayType_ToSameType_IsRefused()
    {
        var device = Room("R1", 100m, 60m);
        device.MarkAsRunning(PlayType.Single);
        var session = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 100m);

        var result = await new ChangePlayTypeHandler(new Repo(session, device), new Uow())
            .HandleAsync(new ChangePlayTypeCommand(session.Id, PlayType.Single));

        Assert.False(result.IsSuccess);
        Assert.Contains("already uses this play type", result.Error);
    }

    [Fact]
    public async Task Transfer_MovieToDeviceWithoutMovieRate_BecomesNormalPlay()
    {
        var from = Room("R1", 100m, 60m);
        from.MarkAsRunning(PlayType.Movie);
        var to = Room("PS2", 40m, null);
        var session = new Session(Guid.NewGuid(), from.Id, PlayType.Movie, 60m);

        var result = await new TransferSessionHandler(new Repo(session, from, to), new Uow())
            .HandleAsync(new TransferSessionCommand(session.Id, to.Id, PlayType.Movie));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(PlayType.Single, session.GetActiveSegment()!.PlayType);
        Assert.Equal(40m, session.GetActiveSegment()!.AppliedHourlyRate);
    }

    [Fact]
    public async Task Transfer_MovieToDeviceWithMovieRate_StaysMovie()
    {
        var from = Room("R1", 100m, 60m);
        from.MarkAsRunning(PlayType.Movie);
        var to = Room("R2", 100m, 70m);
        var session = new Session(Guid.NewGuid(), from.Id, PlayType.Movie, 60m);

        var result = await new TransferSessionHandler(new Repo(session, from, to), new Uow())
            .HandleAsync(new TransferSessionCommand(session.Id, to.Id, PlayType.Movie));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(PlayType.Movie, session.GetActiveSegment()!.PlayType);
        Assert.Equal(70m, session.GetActiveSegment()!.AppliedHourlyRate);
    }

    [Fact]
    public void MovieSpecial_IsPlaySpecialPlusTwenty_WhenNoOwnSpecial()
    {
        // play special 80 -> movie special 100 (play special + 20).
        var d = Room("R1", 100m, 60m, 80m);
        Assert.Equal(100m, d.GetSpecialRate(PlayType.Movie));
        Assert.Equal(80m, d.GetSpecialRate(PlayType.Single));
        Assert.True(d.HasRate(PlayType.Movie));
        Assert.False(Room("R2", 100m, null).HasRate(PlayType.Movie));
    }

    private sealed class Uow : IUnitOfWork
    {
        public int Saves;
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) { Saves++; return Task.FromResult(1); }
    }

    private sealed class Repo : ISessionRepository
    {
        private readonly Session _s; private readonly Dictionary<Guid, Device> _d;
        public Repo(Session s, params Device[] d) { _s = s; _d = d.ToDictionary(x => x.Id); }
        public Task<Session?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(id == _s.Id ? _s : null);
        public Task<Session?> GetActiveByDeviceAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(_s.GetActiveSegment()?.DeviceId == id ? _s : null);
        public Task<Device?> GetDeviceForStartAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_d.GetValueOrDefault(id));
        public Task<Shift?> GetShiftAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(null);
        public Task AddAsync(Session s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

public sealed class SwitchSingleMultiTests
{
    [Fact]
    public async Task ChangePlayType_SingleToMulti_SameDevice_EachPartAtItsOwnRate()
    {
        var device = new Device("R1", "Room");
        device.SetRate(PlayType.Single, 40m);
        device.SetRate(PlayType.Multi, 70m);
        device.MarkAsRunning(PlayType.Single);
        var session = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 40m);
        var handler = new ChangePlayTypeHandler(new Repo(session, device), new Uow());

        var result = await handler.HandleAsync(new ChangePlayTypeCommand(session.Id, PlayType.Multi));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(new[] { 40m, 70m }, session.Segments.Select(s => s.AppliedHourlyRate).ToArray());
        Assert.Equal(new[] { PlayType.Single, PlayType.Multi }, session.Segments.Select(s => s.PlayType).ToArray());
        Assert.All(session.Segments, s => Assert.Equal(device.Id, s.DeviceId));
        Assert.Single(session.Segments, s => s.IsActive);
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private sealed class Repo : ISessionRepository
    {
        private readonly Session _s; private readonly Dictionary<Guid, Device> _d;
        public Repo(Session s, params Device[] d) { _s = s; _d = d.ToDictionary(x => x.Id); }
        public Task<Session?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(id == _s.Id ? _s : null);
        public Task<Session?> GetActiveByDeviceAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(_s.GetActiveSegment()?.DeviceId == id ? _s : null);
        public Task<Device?> GetDeviceForStartAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_d.GetValueOrDefault(id));
        public Task<Shift?> GetShiftAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(null);
        public Task AddAsync(Session s, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeGaming(GHOST.Application.Reads.SaleGamingDetailDto? dto) : GHOST.Application.Reads.ISaleGamingQueries
    {
        public Task<GHOST.Application.Reads.SaleGamingDetailDto?> GetAsync(Guid saleId, CancellationToken ct) => Task.FromResult(dto);
    }

    private static GHOST.Application.Reads.GamingSegmentDto Seg(string type, decimal rate, long seconds) =>
        new("R1", type, rate, DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow, seconds);

    [Fact]
    public async Task MovieAmount_CountsOnlyMovieSegments_RoundedUpOnce()
    {
        // 30 min at 100 (play) + 40 min at 60 (movie) + 20 min at 60 (movie) = movie 60 EGP exactly; play is excluded
        var dto = new GHOST.Application.Reads.SaleGamingDetailDto(Guid.NewGuid(), DateTimeOffset.UtcNow, null, 5400,
            new[] { Seg("Single", 100m, 1800), Seg("Movie", 60m, 2400), Seg("Movie", 60m, 1200) });
        var controller = new GHOST.API.Controllers.SalesController(null!, null!, null!, new FakeGaming(dto), null!);
        var ok = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.MovieAmount(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(60m, (decimal)ok.Value!.GetType().GetProperty("amount")!.GetValue(ok.Value)!);
    }

    [Fact]
    public async Task MovieAmount_NoMovieOrNoSession_IsZero()
    {
        var noMovie = new GHOST.Application.Reads.SaleGamingDetailDto(Guid.NewGuid(), DateTimeOffset.UtcNow, null, 1800, new[] { Seg("Single", 100m, 1800) });
        foreach (var dto in new GHOST.Application.Reads.SaleGamingDetailDto?[] { noMovie, null })
        {
            var controller = new GHOST.API.Controllers.SalesController(null!, null!, null!, new FakeGaming(dto), null!);
            var ok = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await controller.MovieAmount(Guid.NewGuid(), CancellationToken.None));
            Assert.Equal(0m, (decimal)ok.Value!.GetType().GetProperty("amount")!.GetValue(ok.Value)!);
        }
    }
}
