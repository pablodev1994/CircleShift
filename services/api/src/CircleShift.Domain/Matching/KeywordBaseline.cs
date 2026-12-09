using System.Globalization;
using System.Text;

namespace CircleShift.Domain.Matching;

/// <summary>
/// The deterministic keyword-only text similarity used before (and next to)
/// embeddings: two posts' words are compared as sets. It is the baseline the
/// semantic ranker has to beat, and the fallback when no model is available.
/// </summary>
/// <remarks>
/// A keyword is a run of letters or digits, folded to lower case with accents
/// removed (<c>Fotografía</c> → <c>fotografia</c>), at least three characters
/// long and not a common English or Spanish filler word. The similarity of two
/// texts is the Jaccard index of their keyword sets: shared keywords divided by
/// all distinct keywords, so it is always in [0, 1] and symmetric.
/// </remarks>
public static class KeywordBaseline
{
    public const string ModelVersion = "keyword-v1";

    public const int MinKeywordLength = 3;

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "about", "and", "any", "are", "can", "for", "from", "get", "have", "help", "how", "into", "learn", "looking",
        "need", "not", "offer", "our", "please", "request", "some", "teach", "that", "the", "them", "this", "want",
        "what", "who", "will", "with", "you", "your",
        "con", "del", "las", "los", "para", "por", "que", "una", "uno",
    };

    /// <summary>The distinct keywords of <paramref name="text"/>, in ordinal order.</summary>
    public static IReadOnlyList<string> Keywords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var keywords = new SortedSet<string>(StringComparer.Ordinal);
        var word = new StringBuilder();
        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                word.Append(char.ToLowerInvariant(character));
            }
            else
            {
                Add(keywords, word);
            }
        }

        Add(keywords, word);
        return [.. keywords];
    }

    /// <summary>Jaccard index of two keyword sets, and the shared keywords in ordinal order.</summary>
    public static (double Similarity, IReadOnlyList<string> Shared) Compare(IReadOnlyList<string> first, IReadOnlyList<string> second)
    {
        if (first.Count == 0 || second.Count == 0)
        {
            return (0, []);
        }

        var shared = first.Intersect(second, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var union = first.Union(second, StringComparer.Ordinal).Count();
        return ((double)shared.Count / union, shared);
    }

    private static void Add(SortedSet<string> keywords, StringBuilder word)
    {
        if (word.Length >= MinKeywordLength)
        {
            var candidate = word.ToString().Normalize(NormalizationForm.FormC);
            if (!StopWords.Contains(candidate))
            {
                keywords.Add(candidate);
            }
        }

        word.Clear();
    }
}
