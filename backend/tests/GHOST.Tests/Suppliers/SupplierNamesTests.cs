using GHOST.Application.Suppliers;

namespace GHOST.Tests.Suppliers;

/// <summary>
/// Supplier names are free text, so grouping depends entirely on these rules. A wrong rule splits one supplier into
/// two pages or merges two different suppliers, which is why they are pinned here.
/// </summary>
public sealed class SupplierNamesTests
{
    [Theory]
    [InlineData("مصطفى حسنين", "مصطفى حسنين")]
    [InlineData("  مصطفى   حسنين  ", "مصطفى حسنين")]
    [InlineData("\tمصطفى\nحسنين", "مصطفى حسنين")]
    [InlineData("Coca   Cola", "Coca Cola")]
    public void Normalize_TrimsAndCollapsesWhitespace(string raw, string expected)
        => Assert.Equal(expected, SupplierNames.Normalize(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Normalize_ReturnsNullWhenNothingWasTyped(string? raw)
        => Assert.Null(SupplierNames.Normalize(raw));

    [Fact]
    public void Key_IgnoresCaseAndExtraSpaces()
    {
        Assert.Equal(SupplierNames.Key("Coca Cola"), SupplierNames.Key("  coca   COLA "));
        Assert.Equal("مصطفى حسنين", SupplierNames.Key("مصطفى  حسنين"));
    }

    [Fact]
    public void Key_IsEmptyForMissingNames()
    {
        Assert.Equal(string.Empty, SupplierNames.Key(null));
        Assert.Equal(string.Empty, SupplierNames.Key("   "));
    }

    [Fact]
    public void Same_MatchesVariantsOfOneSupplier_AndSeparatesDifferentOnes()
    {
        Assert.True(SupplierNames.Same("مصطفى حسنين", " مصطفى  حسنين"));
        Assert.True(SupplierNames.Same(null, "  "));
        Assert.False(SupplierNames.Same("مصطفى حسنين", "مصطفى حسنى"));
        Assert.False(SupplierNames.Same("مصطفى حسنين", null));
    }

    [Fact]
    public void Normalize_KeepsArabicLettersAndDigits()
        => Assert.Equal("مورد 1042", SupplierNames.Normalize("  مورد 1042 "));
}
