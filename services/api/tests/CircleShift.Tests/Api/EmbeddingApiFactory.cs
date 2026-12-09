using CircleShift.Application.Abstractions;
using CircleShift.Infrastructure.Embeddings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CircleShift.Tests.Api;

/// <summary>
/// The in-memory API with a shiftable clock and an embedding provider that
/// tests can switch into an outage. Rounds of the re-embedding worker are run
/// by the tests themselves.
/// </summary>
public sealed class EmbeddingApiFactory : AccountsApiFactory
{
    public const int MaxAttempts = 2;

    public ShiftableClock Clock { get; } = new();

    public SwitchableEmbeddingProvider Embeddings { get; } = new(new MockEmbeddingProvider(256));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Embeddings:MaxAttempts", MaxAttempts.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);
            services.RemoveAll<IEmbeddingProvider>();
            services.AddSingleton<IEmbeddingProvider>(Embeddings);
        });
    }
}

public sealed class SwitchableEmbeddingProvider(IEmbeddingProvider inner) : IEmbeddingProvider
{
    private int calls;

    /// <summary>When set, every call fails with this code.</summary>
    public string? FailWith { get; set; }

    public int Calls => Volatile.Read(ref calls);

    public string ModelVersion => inner.ModelVersion;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref calls);
        return FailWith is { } code
            ? throw new EmbeddingUnavailableException(code, "The test model is down.")
            : inner.EmbedAsync(texts, cancellationToken);
    }
}
