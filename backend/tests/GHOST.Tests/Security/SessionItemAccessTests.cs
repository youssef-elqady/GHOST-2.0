using GHOST.API.Controllers;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.Tests.Security;

/// <summary>
/// Products on a session are money on an invoice, so adding, removing and listing them needs the same bar as
/// pause/resume/transfer: Staff must have an open shift of their own (decision Nov 25).
/// </summary>
public sealed class SessionItemAccessTests
{
    private sealed class User(Guid? id, bool admin, bool staff) : ICurrentUser
    {
        public Guid? UserId { get; } = id;
        public bool IsAuthenticated => id is not null;
        public bool IsAdmin { get; } = admin;
        public bool IsStaff { get; } = staff;
    }

    private sealed class Shifts(params Shift[] open) : IShiftRepository
    {
        public Task<Shift?> GetWithCashAsync(Guid shiftId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Shift?> GetAsync(Guid shiftId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Shift>>(open);
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Shift>>(open.Where(s => s.StaffUserId == userId).ToList());
        public Task<bool> HandoverExistsAsync(Guid fromShiftId, Guid toShiftId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static SessionsController Controller(ICurrentUser user, IShiftRepository shifts)
        => new(null!, null!, null!, new ShiftAccess(user, null!, shifts), null!, user, null!, null!, null!, null!);

    [Fact]
    public async Task Staff_WithoutAnOpenShift_CannotListAddOrRemoveSessionItems()
    {
        var staff = Guid.NewGuid();
        var controller = Controller(new User(staff, false, true), new Shifts());
        var sessionId = Guid.NewGuid();

        Assert.IsType<ForbidResult>(await controller.ListItems(sessionId, default));
        Assert.IsType<ForbidResult>(await controller.AddItem(sessionId, new SessionsController.AddSessionItemRequest(Guid.NewGuid(), 1m), default));
        Assert.IsType<ForbidResult>(await controller.RemoveItem(sessionId, Guid.NewGuid(), default));
    }
}
