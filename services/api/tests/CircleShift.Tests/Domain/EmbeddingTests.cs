using CircleShift.Application.Abstractions;
using CircleShift.Domain.Matching;
using CircleShift.Infrastructure.Embeddings;
using CircleShift.Tests.Api;

namespace CircleShift.Tests.Domain;

public sealed class EmbeddingTests
{
    [Fact]
    public void Post_text_is_normalized_before_hashing()
    {
        Assert.Equal("Café lessons\nBring a cup.", EmbeddingText.ForPost("  Café lessons ", "Bring a cup.\r\n"));
        Assert.Equal(EmbeddingText.HashForPost("Café lessons", "Bring a cup."), EmbeddingText.HashForPost("Café lessons", "Bring a cup.\r\n"));
        Assert.NotEqual(EmbeddingText.HashForPost("Café lessons", "Bring a cup."), EmbeddingText.HashForPost("Café lessons", "Bring two cups."));
        Assert.Equal("Title only", EmbeddingText.ForPost("Title only", null));
        Assert.Matches("^[0-9a-f]{64}$", EmbeddingText.HashForPost("x", "y"));
    }

    [Fact]
    public void Similarity_is_cosine_clamped_to_the_score_range()
    {
        Assert.Equal(1, EmbeddingText.Similarity([1, 0], [2, 0]), 10);
        Assert.Equal(0, EmbeddingText.Similarity([1, 0], [0, 1]), 10);
        Assert.Equal(0, EmbeddingText.Similarity([1, 0], [-1, 0]));
        Assert.Equal(0, EmbeddingText.Similarity([0, 0], [1, 0]));
        Assert.Equal(Math.Sqrt(0.5), EmbeddingText.Similarity([1, 1], [1, 0]), 6);
        Assert.Throws<ArgumentException>(() => EmbeddingText.Similarity([1, 0], [1, 0, 0]));
    }

    [Fact]
    public void Semantic_similarity_replaces_keyword_similarity_in_the_score()
    {
        var keywordOnly = new MatchSignals(SkillRelation.Same, 0.25, [], [], 0, 60, []);
        Assert.Equal(0.7, MatchScore.Components(keywordOnly).Compatibility);
        Assert.Equal(0.92, MatchScore.Components(keywordOnly with { SemanticSimilarity = 0.8 }).Compatibility);
        Assert.Equal(0.6, MatchScore.Components(keywordOnly with { SemanticSimilarity = 0 }).Compatibility);
        Assert.Equal(1, MatchScore.Components(keywordOnly with { SemanticSimilarity = 7 }).Compatibility);
        Assert.Equal(0.6, MatchScore.Components(keywordOnly with { SemanticSimilarity = double.NaN }).Compatibility);
    }

    [Fact]
    public void Stored_vectors_must_be_finite_bounded_and_hashed()
    {
        var hash = EmbeddingText.HashForPost("a", "b");
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<ArgumentException>(() => PostEmbedding.Create(Guid.NewGuid(), "m", hash, [], now));
        Assert.Throws<ArgumentException>(() => PostEmbedding.Create(Guid.NewGuid(), "m", hash, [1, float.NaN], now));
        Assert.Throws<ArgumentException>(() => PostEmbedding.Create(Guid.NewGuid(), "m", hash, new float[PostEmbedding.MaxDimensions + 1], now));
        Assert.Throws<ArgumentException>(() => PostEmbedding.Create(Guid.NewGuid(), "m", "abc", [1], now));
        Assert.Equal([1f, 2f], PostEmbedding.Create(Guid.NewGuid(), "m", hash, [1, 2], now).Vector);
    }

    [Fact]
    public void Jobs_back_off_and_give_up_after_the_last_attempt()
    {
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var job = EmbeddingJob.For(Guid.NewGuid(), EmbeddingText.HashForPost("a", "b"), now);
        Assert.Equal(EmbeddingJobStatus.Pending, job.Status);
        Assert.Equal(now, job.NextAttemptAt);

        job.Claim(now.AddMinutes(5));
        Assert.Equal(1, job.Attempts);
        Assert.Equal(now.AddMinutes(5), job.NextAttemptAt);
        job.Fail("timeout", now, maxAttempts: 2, EmbeddingJob.Backoff(job.Attempts));
        Assert.Equal(EmbeddingJobStatus.Pending, job.Status);
        Assert.Equal("timeout", job.LastError);
        Assert.Equal(now.AddSeconds(30), job.NextAttemptAt);

        job.Claim(now.AddMinutes(10));
        job.Fail(new string('x', 60), now, maxAttempts: 2, EmbeddingJob.Backoff(job.Attempts));
        Assert.Equal(EmbeddingJobStatus.Failed, job.Status);
        Assert.Equal(EmbeddingJob.ErrorCodeMaxLength, job.LastError!.Length);
        Assert.Equal(now, job.CompletedAt);
        Assert.Throws<InvalidOperationException>(() => job.Complete(now));
        Assert.Throws<InvalidOperationException>(() => job.Claim(now));

        Assert.Equal(TimeSpan.FromSeconds(30), EmbeddingJob.Backoff(1));
        Assert.Equal(TimeSpan.FromSeconds(120), EmbeddingJob.Backoff(3));
        Assert.Equal(TimeSpan.FromHours(1), EmbeddingJob.Backoff(20));
    }

    [Fact]
    public async Task The_mock_provider_is_deterministic_unit_length_and_word_based()
    {
        var provider = new MockEmbeddingProvider(256);
        Assert.Equal("mock-hash-v1@256", provider.ModelVersion);

        var vectors = await provider.EmbedAsync(["Studio portrait lighting", "Portraits with studio lights", "Sourdough bread baking", ""]);
        Assert.Equal(4, vectors.Count);
        Assert.All(vectors, vector => Assert.Equal(256, vector.Length));
        Assert.Equal(vectors[0], (await new MockEmbeddingProvider(256).EmbedAsync(["Studio portrait lighting"]))[0]);
        Assert.Equal(1, Math.Sqrt(vectors[0].Sum(value => (double)value * value)), 5);
        Assert.All(vectors[3], value => Assert.Equal(0, value));

        var related = EmbeddingText.Similarity(vectors[0], vectors[1]);
        var unrelated = EmbeddingText.Similarity(vectors[0], vectors[2]);
        Assert.True(related > 0.4, $"related {related}");
        Assert.True(unrelated < related, $"unrelated {unrelated} vs related {related}");
        Assert.Equal(0, EmbeddingText.Similarity(vectors[0], vectors[3]));
    }

    [Fact]
    public async Task The_quota_refuses_a_batch_that_would_pass_the_daily_limit_and_resets_at_utc_midnight()
    {
        var clock = new ShiftableClock();
        var quota = new EmbeddingQuota(3, clock);
        var inner = new CountingProvider();
        var provider = new QuotaEmbeddingProvider(inner, quota);

        await provider.EmbedAsync(["a", "b"]);
        var refused = await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => provider.EmbedAsync(["c", "d"]));
        Assert.Equal(EmbeddingErrorCodes.QuotaExceeded, refused.Code);
        Assert.Equal(2, inner.Texts);
        await provider.EmbedAsync(["c"]);
        Assert.Equal(3, quota.UsedToday);

        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, quota.UsedToday);
        await provider.EmbedAsync(["d", "e", "f"]);
        Assert.Equal(6, inner.Texts);

        Assert.True(new EmbeddingQuota(0, clock).TryReserve(1_000_000));
    }

    [Theory]
    [InlineData("magic", null, null)]
    [InlineData("http", null, "model")]
    [InlineData("http", "ftp://models.example", "model")]
    [InlineData("http", "http://127.0.0.1:11434/v1", null)]
    public void Bad_provider_settings_stop_startup(string provider, string? baseUrl, string? model)
    {
        var options = new EmbeddingOptions { Provider = provider, BaseUrl = baseUrl, Model = model };
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    [Fact]
    public void Default_settings_use_the_mock()
    {
        var options = new EmbeddingOptions();
        options.Validate();
        Assert.Equal(EmbeddingOptions.MockProvider, options.Provider);
        Assert.Throws<InvalidOperationException>(new EmbeddingOptions { Dimensions = 4 }.Validate);
        Assert.Throws<InvalidOperationException>(new EmbeddingOptions { BatchSize = 0 }.Validate);
    }

    private sealed class CountingProvider : IEmbeddingProvider
    {
        public int Texts { get; private set; }

        public string ModelVersion => "counting";

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            Texts += texts.Count;
            IReadOnlyList<float[]> vectors = [.. texts.Select(_ => new float[] { 1 })];
            return Task.FromResult(vectors);
        }
    }
}
