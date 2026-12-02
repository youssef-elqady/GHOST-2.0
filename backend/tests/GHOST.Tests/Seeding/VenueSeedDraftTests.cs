using GHOST.Application.Seeding;

namespace GHOST.Tests.Seeding;

/// <summary>The reviewed draft in docs/v2 must always be loadable: no duplicate names, every category a real tile, no bad prices.</summary>
public sealed class VenueSeedDraftTests
{
    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "docs", "v2")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, relative);
    }

    [Fact]
    public void DraftMenuPlansWithoutErrors()
    {
        var path = RepoFile(Path.Combine("docs", "v2", "SEED_products_draft_v1.json"));
        var seed = VenueSeedPlanner.Parse(File.ReadAllText(path));

        var plan = VenueSeedPlanner.Plan(
            seed,
            new HashSet<string>(),
            new HashSet<string>(),
            new HashSet<string>(new[]
            {
                "اضافات", "ميلك شيك", "حلويات", "مشروبات جاهزه", "مشروبات بارده",
                "سموزي", "مشروبات ساخنه", "سناكس", "موهيتو", "فريش"
            }),
            new List<(string Product, string Ingredient)>());

        Assert.Empty(plan.Errors);
        Assert.Equal(211, plan.NewProducts.Count);
        Assert.All(plan.NewProducts, product => Assert.Null(product.Price));
    }
}
