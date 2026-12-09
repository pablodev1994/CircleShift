using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using CircleShift.Application.Abstractions;
using CircleShift.Domain.Matching;

namespace CircleShift.Infrastructure.Embeddings;

/// <summary>
/// A deterministic stand-in for a real model, used in CI, the demo and
/// whenever no model is configured. Each text becomes a hashed bag of its
/// keywords (as in <see cref="KeywordBaseline"/>) plus their five-letter
/// prefixes, so "portrait" and "portraits" land close together; the vector is
/// scaled to unit length. It knows nothing about meaning — it exists so the
/// whole embedding pipeline can run and be tested without a model.
/// </summary>
public sealed class MockEmbeddingProvider(int dimensions) : IEmbeddingProvider
{
    public const string Name = "mock-hash-v1";

    public const int PrefixLength = 5;

    public string ModelVersion { get; } = $"{Name}@{dimensions}";

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        IReadOnlyList<float[]> vectors = [.. texts.Select(Embed)];
        return Task.FromResult(vectors);
    }

    public float[] Embed(string text)
    {
        var vector = new float[dimensions];
        foreach (var keyword in KeywordBaseline.Keywords(text))
        {
            Add(vector, $"w:{keyword}");
            if (keyword.Length > PrefixLength)
            {
                Add(vector, $"p:{keyword[..PrefixLength]}");
            }
        }

        var norm = Math.Sqrt(vector.Sum(value => (double)value * value));
        if (norm > 0)
        {
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] = (float)(vector[i] / norm);
            }
        }

        return vector;
    }

    private void Add(float[] vector, string feature)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(feature), hash);
        var bucket = (int)(BinaryPrimitives.ReadUInt32LittleEndian(hash) % (uint)dimensions);
        vector[bucket] += (hash[4] & 1) == 0 ? 1f : -1f;
    }
}
