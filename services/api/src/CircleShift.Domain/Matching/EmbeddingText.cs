using System.Security.Cryptography;
using System.Text;

namespace CircleShift.Domain.Matching;

/// <summary>
/// What is sent to an embedding model for a post, and how vectors are compared.
/// Only the post's public title and body are embedded — never profile fields,
/// languages, availability or anything else a viewer could not already read.
/// </summary>
public static class EmbeddingText
{
    /// <summary>The text embedded for a post: title and body, Unicode NFC, line endings as <c>\n</c>, trimmed.</summary>
    public static string ForPost(string title, string? body)
    {
        var text = $"{title.Trim()}\n{(body ?? string.Empty).Trim()}".Trim();
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Normalize(NormalizationForm.FormC);
    }

    /// <summary>Lower-case hex SHA-256 of the UTF-8 text; a vector is current only while this matches the post.</summary>
    public static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string HashForPost(string title, string? body) => Hash(ForPost(title, body));

    /// <summary>
    /// Cosine similarity mapped to the score range: negative values count as 0,
    /// and a zero vector (nothing to compare) is 0 as well.
    /// </summary>
    public static double Similarity(IReadOnlyList<float> first, IReadOnlyList<float> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (first.Count != second.Count)
        {
            throw new ArgumentException("Vectors of different models cannot be compared.", nameof(second));
        }

        double dot = 0, firstNorm = 0, secondNorm = 0;
        for (var i = 0; i < first.Count; i++)
        {
            dot += (double)first[i] * second[i];
            firstNorm += (double)first[i] * first[i];
            secondNorm += (double)second[i] * second[i];
        }

        if (firstNorm == 0 || secondNorm == 0)
        {
            return 0;
        }

        var cosine = dot / (Math.Sqrt(firstNorm) * Math.Sqrt(secondNorm));
        return double.IsNaN(cosine) ? 0 : Math.Clamp(cosine, 0, 1);
    }
}
