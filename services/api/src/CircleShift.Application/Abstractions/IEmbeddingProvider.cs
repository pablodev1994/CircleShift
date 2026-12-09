namespace CircleShift.Application.Abstractions;

/// <summary>
/// Turns texts into vectors. Implementations wrap a local or hosted model, or
/// the deterministic mock used in CI and when no model is configured. Only the
/// re-embedding worker calls it; match requests read stored vectors and never
/// wait on a model.
/// </summary>
public interface IEmbeddingProvider
{
    /// <summary>
    /// Identifies the vector space (provider, model and dimensions). Stored
    /// vectors are only compared with vectors of the same version.
    /// </summary>
    string ModelVersion { get; }

    /// <summary>One vector per text, in input order, each of the same length.</summary>
    /// <exception cref="EmbeddingUnavailableException">The model could not answer; nothing was embedded.</exception>
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}

/// <summary>
/// The model could not produce vectors right now. <see cref="Code"/> is a short
/// stable reason (see <see cref="EmbeddingErrorCodes"/>) that is safe to store and log.
/// </summary>
public sealed class EmbeddingUnavailableException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}

public static class EmbeddingErrorCodes
{
    public const string Timeout = "timeout";
    public const string QuotaExceeded = "quota_exceeded";
    public const string HttpError = "http_error";
    public const string Unreachable = "unreachable";
    public const string InvalidOutput = "invalid_output";
}
