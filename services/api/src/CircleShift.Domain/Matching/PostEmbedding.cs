namespace CircleShift.Domain.Matching;

/// <summary>
/// The vector of one post's text under one embedding model. Vectors are kept
/// per model version, so switching models never compares vectors from two
/// different spaces; <see cref="ContentHash"/> says which text it was made from.
/// </summary>
public sealed class PostEmbedding
{
    public const int ContentHashLength = 64;

    public const int ModelVersionMaxLength = 120;

    /// <summary>Upper bound on stored dimensions (pgvector's own limit for an indexed column).</summary>
    public const int MaxDimensions = 2000;

    private PostEmbedding()
    {
    }

    public Guid PostId { get; private set; }

    public string ModelVersion { get; private set; } = string.Empty;

    public string ContentHash { get; private set; } = string.Empty;

    public float[] Vector { get; private set; } = [];

    public DateTimeOffset EmbeddedAt { get; private set; }

    public static PostEmbedding Create(Guid postId, string modelVersion, string contentHash, float[] vector, DateTimeOffset now)
    {
        var embedding = new PostEmbedding { PostId = postId, ModelVersion = modelVersion };
        embedding.Replace(contentHash, vector, now);
        return embedding;
    }

    public void Replace(string contentHash, float[] vector, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(vector);
        if (contentHash.Length != ContentHashLength)
        {
            throw new ArgumentException("Expected a hex SHA-256 content hash.", nameof(contentHash));
        }

        if (vector.Length is 0 or > MaxDimensions || vector.Any(value => !float.IsFinite(value)))
        {
            throw new ArgumentException($"A vector has 1-{MaxDimensions} finite values.", nameof(vector));
        }

        ContentHash = contentHash;
        Vector = vector;
        EmbeddedAt = now;
    }
}
