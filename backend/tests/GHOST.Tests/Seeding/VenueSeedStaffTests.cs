using GHOST.Application.Seeding;
using Xunit;

namespace GHOST.Tests.Seeding;

public sealed class VenueSeedStaffTests
{
    private static SeedPlan Run(List<SeedStaff> staff, Dictionary<string, string?>? existing = null)
        => VenueSeedPlanner.Plan(new VenueSeed(1, null, null, null, null, staff), new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), [], existing);

    [Fact]
    public void New_staff_are_planned_with_their_welcome_name()
    {
        var plan = Run([new SeedStaff("mohamed", "محمد روبي", "جحا"), new SeedStaff("ziad", "ذياد", "زوكش")]);
        Assert.Empty(plan.Errors);
        Assert.Equal(2, plan.NewStaff!.Count);
        Assert.Equal("جحا", plan.NewStaff[0].WelcomeName);
    }

    [Fact]
    public void An_existing_user_is_never_changed_but_an_empty_welcome_name_is_filled()
    {
        var plan = Run([new SeedStaff("mohamed", "محمد روبي", "جحا"), new SeedStaff("ziad", "ذياد", "زوكش")],
            new() { ["MOHAMED"] = null, ["ZIAD"] = "اسم قديم" });
        Assert.Empty(plan.NewStaff!);
        Assert.Single(plan.WelcomeNameFills!);
        Assert.Equal("mohamed", plan.WelcomeNameFills![0].UserName);
        Assert.Contains("staff exists: ziad", plan.Skipped);
    }

    [Fact]
    public void Bad_or_repeated_staff_rows_are_errors()
    {
        var plan = Run([new SeedStaff("", "x", null), new SeedStaff("a", "A", null), new SeedStaff("A", "A2", null), new SeedStaff("b", "B", new string('و', 61))]);
        Assert.Equal(3, plan.Errors.Count);
        Assert.Single(plan.NewStaff!);
    }
}
