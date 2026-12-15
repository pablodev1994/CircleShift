using System.Text.RegularExpressions;

namespace CircleShift.Domain.Moderation;

/// <summary>
/// Deterministic first-pass checks over sanitized evidence text. They only
/// point at spans a moderator should look at (contact details, money, links,
/// mentions of minors); they never decide anything and have no confidence
/// score — a match is a match.
/// </summary>
public static partial class ModerationRules
{
    public const string Version = "rules-v1";

    public const int MaxMatchesPerRule = 10;

    /// <summary>Each rule's label, pattern and the fewest digits a match needs (phone numbers need 7).</summary>
    private static readonly (string Label, Regex Pattern, int MinDigits)[] Rules =
    [
        ("contact_sharing", Email(), 0),
        ("contact_sharing", Phone(), 7),
        ("contact_sharing", Handles(), 0),
        ("paid_service", Money(), 0),
        ("paid_service", PaymentWords(), 0),
        ("spam", Link(), 0),
        ("minor_safety", Minors(), 0),
    ];

    /// <summary>All rule matches in <paramref name="text"/>, ordered by position.</summary>
    public static IReadOnlyList<SuggestedLabel> Check(string text)
    {
        var found = new List<SuggestedLabel>();
        var dates = DateTimeInText().Matches(text).Select(match => (Start: match.Index, End: match.Index + match.Length)).ToList();
        foreach (var (label, pattern, minDigits) in Rules)
        {
            var matches = pattern.Matches(text)
                .Where(match => match.Value.Count(char.IsAsciiDigit) >= minDigits
                    && (minDigits == 0 || !IsDateOrTime(match, dates)));
            foreach (var match in matches.Take(MaxMatchesPerRule))
            {
                found.Add(new SuggestedLabel(label, null, match.Index, match.Length));
            }
        }

        return [.. found
            .DistinctBy(suggestion => (suggestion.Label, suggestion.Start, suggestion.Length))
            .OrderBy(suggestion => suggestion.Start)
            .ThenBy(suggestion => suggestion.Label, StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Email();

    [GeneratedRegex(@"\+?\d[\d ().-]{5,}\d", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Phone();

    /// <summary>
    /// Dates and times (2026-12-20, 20/12/2026 18:30, 20.12.2026 18.30) are not
    /// phone numbers: a digit run that lies inside a date with an optional time
    /// is skipped. The phone pattern stops at "/" and ":", so it may see only
    /// part of the date ("2026 18" of "20/12/2026 18:30").
    /// </summary>
    private static bool IsDateOrTime(Match match, List<(int Start, int End)> dates) =>
        dates.Any(date => date.Start <= match.Index && match.Index + match.Length <= date.End);

    [GeneratedRegex(@"(?<!\d)\d{1,4}[-/.]\d{1,2}[-/.]\d{1,4}(?: \d{1,2}(?:[:.]\d{2})?)?(?!\d)", RegexOptions.CultureInvariant, 200)]
    private static partial Regex DateTimeInText();

    [GeneratedRegex(@"\b(whatsapp|telegram|signal me|instagram|insta|snapchat|tiktok|facebook)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Handles();

    [GeneratedRegex(@"[$€£]\s?\d+|\b\d+([.,]\d+)?\s?(usd|eur|cop|pesos|dollars|euros|bucks)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Money();

    [GeneratedRegex(@"\b(paypal|venmo|bizum|nequi|cash only|pay me|per hour fee|hourly rate)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex PaymentWords();

    [GeneratedRegex(@"\b(https?://|www\.)\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Link();

    [GeneratedRegex(@"\b(minors?|under 18|underage|(1[0-7]|[1-9]) ?(years? old|yo)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Minors();
}

/// <summary>
/// One suggested policy label and the span of evidence text it points at
/// (UTF-16 offsets). <see cref="Confidence"/> is null for rule matches.
/// </summary>
public sealed record SuggestedLabel(string Label, double? Confidence, int Start, int Length)
{
    /// <summary>
    /// True when the label is known, the span lies inside <paramref name="text"/>
    /// without splitting a surrogate pair, and the confidence is 0-1.
    /// </summary>
    public bool IsValidFor(string text) =>
        ModerationPolicy.IsSuggestionLabel(Label)
        && Start >= 0
        && Length > 0
        && Start <= text.Length
        && Length <= text.Length - Start
        && !SplitsPair(text, Start)
        && !SplitsPair(text, Start + Length)
        && (Confidence is null || (double.IsFinite(Confidence.Value) && Confidence.Value is >= 0 and <= 1));

    /// <summary>A boundary at <paramref name="index"/> falls between the two halves of one character.</summary>
    private static bool SplitsPair(string text, int index) =>
        index > 0 && index < text.Length && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]);
}
