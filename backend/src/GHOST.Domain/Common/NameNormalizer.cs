using System.Text;
using System.Text.RegularExpressions;

namespace GHOST.Domain.Common;

/// <summary>
/// One rule for "is this the same person's name": trim, single spaces, Arabic letter variants folded, diacritics dropped, lower case.
/// Mirrors foldName in the frontend (lib/customer-search.ts). The display name is always stored as typed.
/// </summary>
public static partial class NameNormalizer
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static string Fold(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        var text = Spaces().Replace(name.Trim(), " ");
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case 'أ': case 'إ': case 'آ': case 'ٱ': sb.Append('ا'); break;
                case 'ى': sb.Append('ي'); break;
                case 'ة': sb.Append('ه'); break;
                case >= '\u064B' and <= '\u0652': case '\u0640': break;
                default: sb.Append(char.ToLowerInvariant(ch)); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>The name as it will be shown: trimmed with single spaces, letters untouched.</summary>
    public static string Display(string? name) => string.IsNullOrWhiteSpace(name) ? string.Empty : Spaces().Replace(name.Trim(), " ");
}
