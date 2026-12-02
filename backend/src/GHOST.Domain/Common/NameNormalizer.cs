using System.Text;
using System.Text.RegularExpressions;

namespace GHOST.Domain.Common;

/// <summary>
/// One rule for "is this the same person's name": see Fold.
/// Mirrors foldName in the frontend (lib/customer-search.ts). The display name is always stored as typed.
/// </summary>
public static partial class NameNormalizer
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>
    /// Fold rule F1 (docs/v2): NFKC, drop tatweel / Arabic marks U+064B..065F and U+0670 / zero-width and bidi marks,
    /// fold alef, yaa, taa marbuta variants, Arabic-Indic digits to ASCII, lower-case ASCII letters only, collapse
    /// the fixed whitespace set to one space and trim. An empty result means the name is invalid.
    /// Must stay identical to foldName in frontend/lib/customer-search.ts.
    /// </summary>
    public static string Fold(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return string.Empty;
        string text;
        try { text = name.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return string.Empty; } // lone surrogate: not a valid name
        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var ch in text)
        {
            if (IsDropped(ch)) continue;
            if (IsSpace(ch)) { pendingSpace = sb.Length > 0; continue; }
            if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
            sb.Append(ch switch
            {
                '\u0623' or '\u0625' or '\u0622' or '\u0671' => '\u0627',
                '\u0649' => '\u064A',
                '\u0629' => '\u0647',
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                >= 'A' and <= 'Z' => (char)(ch + 32),
                _ => ch,
            });
        }
        return sb.ToString();
    }

    private static bool IsDropped(char c) =>
        c == '\u0640' || c == '\u0670' || (c >= '\u064B' && c <= '\u065F') ||
        (c >= '\u200B' && c <= '\u200F') || c == '\u061C' || c == '\uFEFF';

    private static bool IsSpace(char c) =>
        (c >= '\u0009' && c <= '\u000D') || c == ' ' || c == '\u0085' || c == '\u00A0' || c == '\u1680' ||
        (c >= '\u2000' && c <= '\u200A') || c == '\u2028' || c == '\u2029' || c == '\u202F' || c == '\u205F' || c == '\u3000';

    /// <summary>The name as it will be shown: trimmed with single spaces, letters untouched.</summary>
    public static string Display(string? name) => string.IsNullOrWhiteSpace(name) ? string.Empty : Spaces().Replace(name.Trim(), " ");
}
