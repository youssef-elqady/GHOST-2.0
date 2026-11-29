using GHOST.API.Controllers;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Tasks;

public sealed class StaffTaskTests
{
    private sealed class FakeUser(Guid? id, bool admin) : ICurrentUser
    {
        public Guid? UserId => id;
        public bool IsAuthenticated => id is not null;
        public bool IsAdmin => admin;
        public bool IsStaff => !admin;
    }

    private static readonly Guid AdminId = Guid.NewGuid();
    private static readonly Guid StaffA = Guid.NewGuid();
    private static readonly Guid StaffB = Guid.NewGuid();

    private static GHOSTDbContext NewDb()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.AddRange(
            new ApplicationUser { Id = AdminId, UserName = "admin", FullName = "الإدارة" },
            new ApplicationUser { Id = StaffA, UserName = "a", FullName = "محمد" },
            new ApplicationUser { Id = StaffB, UserName = "b", FullName = "أحمد" });
        db.SaveChanges();
        return db;
    }

    private static StaffTasksController As(GHOSTDbContext db, Guid id, bool admin)
        => new(db, new FakeUser(id, admin), new AuditTrail(db));

    [Fact]
    public void Create_RejectsEmptyOrTooLongTitle_AndTrims()
    {
        Assert.Throws<BusinessRuleValidationException>(() => StaffTask.Create(StaffA, AdminId, "   ", null, null));
        Assert.Throws<BusinessRuleValidationException>(() => StaffTask.Create(StaffA, AdminId, new string('x', 121), null, null));
        Assert.Equal("جرد الثلاجة", StaffTask.Create(StaffA, AdminId, "  جرد الثلاجة ", " ", null).Title);
    }

    [Fact]
    public void ClosedTask_NeverChangesAgain()
    {
        var task = StaffTask.Create(StaffA, AdminId, "تنظيف", null, null);
        task.MarkDone("تم");
        Assert.Equal(StaffTaskStatus.Done, task.Status);
        Assert.NotNull(task.ClosedAt);
        Assert.Throws<BusinessRuleValidationException>(() => task.Cancel());
        Assert.Throws<BusinessRuleValidationException>(() => task.MarkDone(null));
    }

    [Fact]
    public async Task AdminCreates_StaffSeesOnlyOwnOpenTasks_AndCompletes_AllAudited()
    {
        await using var db = NewDb();
        Assert.IsType<ObjectResult>(await As(db, AdminId, true).Create(new(StaffA, "جرد الثلاجة", "قبل الإغلاق", new DateOnly(2026, 12, 1)), default));
        await As(db, AdminId, true).Create(new(StaffB, "مهمة أحمد", null, null), default);

        var mine = Assert.IsAssignableFrom<IEnumerable<StaffTasksController.TaskDto>>(Assert.IsType<OkObjectResult>(await As(db, StaffA, false).List(null, default)).Value).ToList();
        var task = Assert.Single(mine);
        Assert.Equal("جرد الثلاجة", task.Title);
        Assert.Equal(new DateOnly(2026, 12, 1), task.DueDate);

        // staff B cannot complete staff A's task
        Assert.IsType<NotFoundObjectResult>(await As(db, StaffB, false).Done(task.Id, new(null), default));
        Assert.IsType<NoContentResult>(await As(db, StaffA, false).Done(task.Id, new("تم"), default));

        // done tasks leave the staff list, but the Admin still sees them as Done
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<StaffTasksController.TaskDto>>(Assert.IsType<OkObjectResult>(await As(db, StaffA, false).List(null, default)).Value));
        var all = Assert.IsAssignableFrom<IEnumerable<StaffTasksController.TaskDto>>(Assert.IsType<OkObjectResult>(await As(db, AdminId, true).List(null, default)).Value).ToList();
        Assert.Equal(2, all.Count);
        Assert.Equal("Done", all.Single(t => t.Id == task.Id).Status);

        Assert.Equal(new[] { "StaffTask.Created", "StaffTask.Created", "StaffTask.Done" }, db.AuditLogs.Select(a => a.Action).ToArray().Order().ToArray());
    }

    [Fact]
    public async Task Cancel_ClosesOpenTask_ButNotADoneOne_AndUnknownStaffIsRejected()
    {
        await using var db = NewDb();
        Assert.IsType<BadRequestObjectResult>(await As(db, AdminId, true).Create(new(Guid.NewGuid(), "x", null, null), default));
        Assert.IsType<BadRequestObjectResult>(await As(db, AdminId, true).Create(new(StaffA, " ", null, null), default));

        await As(db, AdminId, true).Create(new(StaffA, "مهمة", null, null), default);
        var id = db.StaffTasks.Single().Id;
        Assert.IsType<NoContentResult>(await As(db, AdminId, true).Cancel(id, default));
        Assert.IsType<BadRequestObjectResult>(await As(db, AdminId, true).Cancel(id, default));
        Assert.IsType<NotFoundObjectResult>(await As(db, StaffA, false).Done(Guid.NewGuid(), new(null), default));
        Assert.Contains(db.AuditLogs, a => a.Action == "StaffTask.Cancelled");
    }
}
