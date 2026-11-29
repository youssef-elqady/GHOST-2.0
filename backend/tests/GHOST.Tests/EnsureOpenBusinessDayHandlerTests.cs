using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.BusinessDays.EnsureOpen;
using GHOST.Application.BusinessDays.OpenBusinessDay;
using GHOST.Domain.Entities;

namespace GHOST.Tests;

public sealed class EnsureOpenBusinessDayHandlerTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);

    [Fact]
    public async Task OpensTodayWhenNoDayIsOpen()
    {
        var repo = new FakeBusinessDayRepository(); var uow = new FakeUnitOfWork();
        var handler = new EnsureOpenBusinessDayHandler(repo, new OpenBusinessDayHandler(repo, uow), uow);
        var result = await handler.HandleAsync(Today);
        Assert.True(result.IsSuccess, result.Error);
        var day = Assert.Single(repo.BusinessDays);
        Assert.Equal(Today, day.BusinessDate); Assert.Equal(day.Id, result.Value); Assert.Equal(1, uow.SaveCalls);
    }

    [Fact]
    public async Task ReturnsTheOpenDayAndChangesNothing()
    {
        var open = new BusinessDay(Today);
        var repo = new FakeBusinessDayRepository(open); var uow = new FakeUnitOfWork();
        var handler = new EnsureOpenBusinessDayHandler(repo, new OpenBusinessDayHandler(repo, uow), uow);
        var result = await handler.HandleAsync(Today);
        Assert.True(result.IsSuccess); Assert.Equal(open.Id, result.Value);
        Assert.Single(repo.BusinessDays); Assert.Equal(0, uow.SaveCalls);
    }

    [Fact]
    public async Task ClosesAStaleDayWithNoOpenShiftAndOpensToday()
    {
        var old = new BusinessDay(new DateOnly(2026, 11, 29));
        var repo = new FakeBusinessDayRepository(old); var uow = new FakeUnitOfWork();
        var handler = new EnsureOpenBusinessDayHandler(repo, new OpenBusinessDayHandler(repo, uow), uow);
        var result = await handler.HandleAsync(Today);
        Assert.True(result.IsSuccess, result.Error);
        Assert.True(old.IsClosed); Assert.NotNull(old.ClosedAt);
        Assert.Equal(2, repo.BusinessDays.Count);
        var today = repo.BusinessDays.Single(day => !day.IsClosed);
        Assert.Equal(Today, today.BusinessDate); Assert.Equal(today.Id, result.Value);
    }

    [Fact]
    public async Task ClosesAStaleDayWhoseShiftsAreAllClosed()
    {
        var old = new BusinessDay(new DateOnly(2026, 11, 29));
        var shift = old.OpenShift(Guid.NewGuid(), 100); shift.Close(100, null);
        var repo = new FakeBusinessDayRepository(old); var uow = new FakeUnitOfWork();
        var handler = new EnsureOpenBusinessDayHandler(repo, new OpenBusinessDayHandler(repo, uow), uow);
        var result = await handler.HandleAsync(Today);
        Assert.True(result.IsSuccess, result.Error); Assert.True(old.IsClosed);
        Assert.NotEqual(old.Id, result.Value);
    }

    [Fact]
    public async Task NeverClosesAStaleDayThatHasAnOpenShift()
    {
        var old = new BusinessDay(new DateOnly(2026, 11, 29));
        old.OpenShift(Guid.NewGuid(), 100);
        var repo = new FakeBusinessDayRepository(old); var uow = new FakeUnitOfWork();
        var handler = new EnsureOpenBusinessDayHandler(repo, new OpenBusinessDayHandler(repo, uow), uow);
        var result = await handler.HandleAsync(Today);
        Assert.True(result.IsSuccess); Assert.Equal(old.Id, result.Value);
        Assert.False(old.IsClosed); Assert.Single(repo.BusinessDays); Assert.Equal(0, uow.SaveCalls);
    }

    [Fact]
    public async Task CallingTwiceAfterRolloverCreatesOnlyOneNewDay()
    {
        var old = new BusinessDay(new DateOnly(2026, 11, 29));
        var repo = new FakeBusinessDayRepository(old); var uow = new FakeUnitOfWork();
        var handler = new EnsureOpenBusinessDayHandler(repo, new OpenBusinessDayHandler(repo, uow), uow);
        var first = await handler.HandleAsync(Today); var second = await handler.HandleAsync(Today);
        Assert.Equal(first.Value, second.Value); Assert.Equal(2, repo.BusinessDays.Count);
    }

    [Fact]
    public async Task CallingTwiceCreatesOnlyOneDay()
    {
        var repo = new FakeBusinessDayRepository(); var uow = new FakeUnitOfWork();
        var handler = new EnsureOpenBusinessDayHandler(repo, new OpenBusinessDayHandler(repo, uow), uow);
        var first = await handler.HandleAsync(Today); var second = await handler.HandleAsync(Today);
        Assert.Equal(first.Value, second.Value); Assert.Single(repo.BusinessDays);
    }

    [Fact]
    public async Task FailsWhenTodayWasAlreadyClosed()
    {
        var closed = new BusinessDay(Today); closed.Close();
        var repo = new FakeBusinessDayRepository(closed); var uow = new FakeUnitOfWork();
        var handler = new EnsureOpenBusinessDayHandler(repo, new OpenBusinessDayHandler(repo, uow), uow);
        var result = await handler.HandleAsync(Today);
        Assert.False(result.IsSuccess); Assert.Single(repo.BusinessDays);
    }

    private sealed class FakeBusinessDayRepository : IBusinessDayRepository
    {
        public List<BusinessDay> BusinessDays { get; } = new();

        public FakeBusinessDayRepository(params BusinessDay[] businessDays)
        {
            BusinessDays.AddRange(businessDays);
        }

        public Task<BusinessDay?> GetForShiftOpeningAsync(
            Guid businessDayId,
            CancellationToken cancellationToken = default)
            => Task.FromResult(BusinessDays.FirstOrDefault(day => day.Id == businessDayId));

        public Task<BusinessDay?> GetByDateAsync(
            DateOnly businessDate,
            CancellationToken cancellationToken = default)
            => Task.FromResult(BusinessDays.FirstOrDefault(day => day.BusinessDate == businessDate));

        public Task<BusinessDay?> GetOpenAsync(
            CancellationToken cancellationToken = default)
            => Task.FromResult(BusinessDays.FirstOrDefault(day => !day.IsClosed));

        public Task AddAsync(
            BusinessDay businessDay,
            CancellationToken cancellationToken = default)
        {
            BusinessDays.Add(businessDay);
            return Task.CompletedTask;
        }
    }

    private class FakeUnitOfWork : IUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public virtual Task<int> SaveChangesAsync(
            CancellationToken cancellationToken = default)
        {
            SaveCalls++;
            return Task.FromResult(1);
        }
    }
}
