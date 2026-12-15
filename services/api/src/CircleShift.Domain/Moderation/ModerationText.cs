using System.Globalization;
using System.Text;

namespace CircleShift.Domain.Moderation;

/// <summary>
/// Turns reported content into the evidence text moderators read and the
/// checks look at. Unicode is folded to NFKC (so full-width or styled letters
/// read as plain ones), invisible format characters (zero-width spaces, bidi
/// overrides) and control characters other than line breaks are removed, and
/// the length is capped. Evidence spans are UTF-16 offsets into this text.
/// </summary>
public static class ModerationText
{
    public const int MaxLength = 4000;

    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var folded = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Normalize(NormalizationForm.FormKC);
        var builder = new StringBuilder(folded.Length);
        foreach (var character in folded)
        {
            if (character == '\n' || character == '\t')
            {
                builder.Append(character == '\t' ? ' ' : '\n');
                continue;
            }

            var category = char.GetUnicodeCategory(character);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            builder.Append(character);
        }

        var clean = builder.ToString().Trim();
        if (clean.Length <= MaxLength)
        {
            return clean;
        }

        // Never cut a surrogate pair in half.
        var cut = char.IsHighSurrogate(clean[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return clean[..cut];
    }
}
