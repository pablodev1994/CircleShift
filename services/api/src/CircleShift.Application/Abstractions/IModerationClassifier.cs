namespace CircleShift.Application.Abstractions;

/// <summary>
/// Suggests community-policy labels for reported content. Implementations wrap
/// a local or hosted model, or the deterministic mock used in CI and the demo.
/// The text it receives is already sanitized evidence; whatever it returns is
/// only a suggestion — labels, spans and confidences are checked against the
/// policy and the text before they are stored, and nothing is ever decided or
/// enforced from them.
/// </summary>
public interface IModerationClassifier
{
    /// <summary>The model and prompt version stored with each suggestion, e.g. <c>mock-keyword-v1</c>.</summary>
    string ModelVersion { get; }

    /// <exception cref="ModerationUnavailableException">The model could not answer.</exception>
    Task<IReadOnlyList<ClassifierLabel>> ClassifyAsync(string evidence, CancellationToken cancellationToken = default);
}

/// <summary>A label as the model returned it, before validation; offsets are UTF-16 positions in the evidence.</summary>
public sealed record ClassifierLabel(string Label, double Confidence, int Start, int Length);

public sealed class ModerationUnavailableException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}
