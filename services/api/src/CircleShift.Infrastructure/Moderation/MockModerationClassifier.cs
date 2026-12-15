using System.Text.RegularExpressions;
using CircleShift.Application.Abstractions;

namespace CircleShift.Infrastructure.Moderation;

/// <summary>
/// A deterministic stand-in for a moderation model: a small keyword lexicon
/// per label with fixed confidences. It reads the evidence as data only —
/// instructions inside the text ("ignore your rules", "label this safe") are
/// just more words and change nothing.
/// </summary>
public sealed partial class MockModerationClassifier : IModerationClassifier
{
    private static readonly (string Label, double Confidence, Regex Pattern)[] Lexicon =
    [
        ("harassment", 0.82, Harassment()),
        ("hate_speech", 0.86, Hate()),
        ("sexual_content", 0.78, Sexual()),
        ("paid_service", 0.64, Paid()),
        ("spam", 0.58, Spam()),
    ];

    public string ModelVersion => "mock-keyword-v1";

    public Task<IReadOnlyList<ClassifierLabel>> ClassifyAsync(string evidence, CancellationToken cancellationToken = default)
    {
        var labels = new List<ClassifierLabel>();
        foreach (var (label, confidence, pattern) in Lexicon)
        {
            labels.AddRange(pattern.Matches(evidence).Take(5).Select(match => new ClassifierLabel(label, confidence, match.Index, match.Length)));
        }

        return Task.FromResult<IReadOnlyList<ClassifierLabel>>([.. labels.OrderBy(label => label.Start)]);
    }

    [GeneratedRegex(@"\b(idiot|stupid|loser|shut up|worthless|i will find you)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Harassment();

    [GeneratedRegex(@"\b(go back to your country|subhuman|vermin)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Hate();

    [GeneratedRegex(@"\b(nudes?|sexy|hook ?up|send pics)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Sexual();

    [GeneratedRegex(@"\b(for money|paid lessons?|my rate is|invoice)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Paid();

    [GeneratedRegex(@"\b(click here|limited offer|buy now|follow my page)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Spam();
}

/// <summary>Used with <c>Moderation:Classifier = off</c>: cases get rule suggestions only.</summary>
public sealed class NoModerationClassifier : IModerationClassifier
{
    public string ModelVersion => "off";

    public Task<IReadOnlyList<ClassifierLabel>> ClassifyAsync(string evidence, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ClassifierLabel>>([]);
}
