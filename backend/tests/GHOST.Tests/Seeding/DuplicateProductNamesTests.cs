using GHOST.Application.Seeding;

namespace GHOST.Tests.Seeding;

/// <summary>
/// DEF-1 on the seed side (owner's decision, 21 Dec 2026): the loader used to throw a duplicate-key exception on a database
/// that already held the same name twice, because it keyed its lookup by the folded name. It now reports the names and
/// stops before anything is planned or written. It never merges, renames or deletes: resolving the rows is the owner's call.
/// </summary>
public sealed class DuplicateProductNamesTests
{
    [Fact]
    public void Two_names_that_differ_only_by_spacing_are_one_duplicate()
    {
        var found = VenueSeedPlanner.FindDuplicateNames(["كولا", "  كولا  "]);

        var one = Assert.Single(found);
        Assert.Equal(2, one.Rows);
    }

    [Fact]
    public void Two_names_that_differ_only_by_case_are_one_duplicate()
    {
        var one = Assert.Single(VenueSeedPlanner.FindDuplicateNames(["Cola", "COLA"]));
        Assert.Equal(2, one.Rows);
    }

    [Fact]
    public void Two_names_that_differ_only_by_an_Arabic_letter_variant_are_one_duplicate()
    {
        // أ and ا are the same letter for every name comparison in the system, so these are one item.
        var one = Assert.Single(VenueSeedPlanner.FindDuplicateNames(["أحمد", "احمد"]));
        Assert.Equal(2, one.Rows);
    }

    [Fact]
    public void A_product_and_an_ingredient_with_the_same_name_are_one_duplicate()
    {
        // The seed keeps one namespace for products and ingredients, so the loader must not accept the second row either.
        var one = Assert.Single(VenueSeedPlanner.FindDuplicateNames(["ليمون", "ليمون"]));
        Assert.Equal(2, one.Rows);
    }

    [Fact]
    public void Names_that_are_actually_different_are_not_reported()
    {
        // The owner's 6 Dec 2026 decision keeps the ingredient form of a name as its own item.
        Assert.Empty(VenueSeedPlanner.FindDuplicateNames(["ليمون", "ليمون (خامة)", "شاي فتلة", "شاي فتلة (خامة)"]));
    }

    [Fact]
    public void A_clean_catalogue_reports_nothing()
    {
        Assert.Empty(VenueSeedPlanner.FindDuplicateNames(["كولا", "شيبسي", "عصير مانجو"]));
    }

    [Fact]
    public void A_name_with_nothing_in_it_is_ignored_rather_than_grouped()
    {
        // Two blank names would otherwise look like one duplicate; the entity refuses such a name long before this.
        Assert.Empty(VenueSeedPlanner.FindDuplicateNames(["", "   ", "كولا"]));
    }
}
