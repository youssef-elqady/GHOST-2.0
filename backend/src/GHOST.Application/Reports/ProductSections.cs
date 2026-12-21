using System.Text.RegularExpressions;
using GHOST.Domain.Common;

namespace GHOST.Application.Reports;

/// <summary>
/// The drink question, answered once for the whole server: is this product a drink (so it belongs on the drinks line of
/// the profit statement) or is it something else sold on its own line? The rule is the one the POS tiles already use
/// (frontend/lib/categories.ts): the stored category is free text, the built-in tiles are recognised by their names, and
/// an older or hand-typed name is read by its words, on folded text (no diacritics, ا for أ/إ/آ, ه for ة, ي for ى).
/// The profit statement's drinks line is built on this, so the page never has to decide it a second time.
/// </summary>
public static class ProductSections
{
    private static readonly HashSet<string> DrinkNames = new(StringComparer.Ordinal)
    {
        NameNormalizer.Fold("فريش"),
        NameNormalizer.Fold("سموزي"),
        NameNormalizer.Fold("موهيتو"),
        NameNormalizer.Fold("ميلك شيك"),
        NameNormalizer.Fold("مشروبات باردة"),
        NameNormalizer.Fold("مشروبات ساخنة"),
        NameNormalizer.Fold("مشروبات جاهزة"),
    };

    private static readonly HashSet<string> OtherNames = new(StringComparer.Ordinal)
    {
        NameNormalizer.Fold("حلويات"),
        NameNormalizer.Fold("سناكس"),
        NameNormalizer.Fold("إضافات"),
    };

    /// <summary>
    /// The words, in the POS order: the first one that matches decides. A name that matches nothing is not a drink -
    /// an unknown category is something sold on the shelf, and the products line is where an unknown belongs.
    /// </summary>
    private static readonly (Regex Pattern, bool Drink)[] Keywords =
    [
        (new Regex("فريش|عصير طازج|طازج", RegexOptions.Compiled), true),
        (new Regex("سموزي|سموذي", RegexOptions.Compiled), true),
        (new Regex("موهيتو", RegexOptions.Compiled), true),
        (new Regex("ميلك شيك", RegexOptions.Compiled), true),
        (new Regex("ساخن|شاي|قهوه|نسكافيه|كابتشينو|لاتيه|ينسون|حلبه|قرفه|سحلب", RegexOptions.Compiled), true),
        (new Regex("تعمل في المكان|ايس|مشروبات باردي?ه?", RegexOptions.Compiled), true),
        (new Regex("اضافه|اضافات", RegexOptions.Compiled), false),
        (new Regex("غازي|بيبسي|كولا|ميرندا|سفن|سبرايت|مياه|ماء|مشروب|طاقه|ريد بول|مونستر|عصير|تويست|ستينج", RegexOptions.Compiled), true),
        (new Regex("حلو|شوكولا|كيك|معمول", RegexOptions.Compiled), false),
        (new Regex("بسكويت|شيبسي|شيبس|سناك|دوريتوس|تشيتوس|اندومي|فشار|مقرمش", RegexOptions.Compiled), false),
    ];

    /// <summary>True when the product is a drink. The name is read too, because the old "made on site" category only says so by the product's own words.</summary>
    public static bool IsDrink(string? category, string? name = null)
    {
        var folded = NameNormalizer.Fold(category);
        if (DrinkNames.Contains(folded)) return true;
        if (OtherNames.Contains(folded)) return false;

        var text = folded + " " + NameNormalizer.Fold(name);
        foreach (var (pattern, drink) in Keywords)
            if (pattern.IsMatch(text))
                return drink;
        return false;
    }
}
