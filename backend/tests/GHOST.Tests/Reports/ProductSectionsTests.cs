using GHOST.Application.Reports;

namespace GHOST.Tests.Reports;

/// <summary>
/// Which side of the profit page a product lands on: the drinks line or the products line. The rule is the POS's own
/// (a built-in tile by name, an older or hand-typed category by its words), applied on folded text, so a category typed
/// with different letter shapes or with diacritics still lands where the POS shows it.
/// </summary>
public sealed class ProductSectionsTests
{
    [Theory]
    [InlineData("مشروبات غازية", "كولا", true)]
    [InlineData("مشروبات باردة", "عصير", true)]
    [InlineData("مشروبات ساخنة", "شاي", true)]
    [InlineData("فريش", "برتقال", true)]
    [InlineData("سموزي", "مانجو", true)]
    [InlineData("موهيتو", "ليمون", true)]
    [InlineData("ميلك شيك", "شوكولاتة", true)]
    [InlineData("مياه", "مياه معدنية", true)]
    [InlineData("عصائر", "عصير قصب", true)]
    [InlineData("مشروبات باردة تُعمل في المكان", "سموزي فراولة", true)]
    public void A_drink_category_lands_on_the_drinks_line(string category, string name, bool expected)
        => Assert.Equal(expected, ProductSections.IsDrink(category, name));

    [Theory]
    [InlineData("سناكس أخرى", "شيبسي", false)]
    [InlineData("حلويات وشوكولاتة", "كيك", false)]
    [InlineData("إضافات", "كاتشب", false)]
    [InlineData("بسكويت", "أوريو", false)]
    [InlineData("", "منتج", false)]
    [InlineData(null, null, false)]
    public void Everything_else_lands_on_the_products_line(string? category, string? name, bool expected)
        => Assert.Equal(expected, ProductSections.IsDrink(category, name));

    [Fact]
    public void The_letter_shapes_and_diacritics_do_not_move_a_product()
    {
        // The same category typed with أ/إ or with a diacritic is the same category: the fold is the one the whole app uses.
        Assert.Equal(ProductSections.IsDrink("مشروبات ساخنة"), ProductSections.IsDrink("مَشْرُوبَات سَاخِنَة"));
        Assert.Equal(ProductSections.IsDrink("إضافات"), ProductSections.IsDrink("اضافات"));
    }
}
