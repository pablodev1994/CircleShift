using CircleShift.Application.Abstractions;

namespace CircleShift.Infrastructure.Embeddings;

/// <summary>
/// Caps how many texts are sent to a paid or shared model per UTC day. The
/// budget is checked before the call, so a refused batch costs nothing; it is
/// counted per process (one worker per deployment for now).
/// </summary>
public sealed class QuotaEmbeddingProvider(IEmbeddingProvider inner, EmbeddingQuota quota) : IEmbeddingProvider
{
    public string ModelVersion => inner.ModelVersion;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (!quota.TryReserve(texts.Count))
        {
            throw new EmbeddingUnavailableException(
                EmbeddingErrorCodes.QuotaExceeded,
                "Today's embedding budget is used up; the jobs are retried later.");
        }

        return inner.EmbedAsync(texts, cancellationToken);
    }
}

/// <summary>Texts sent per UTC day against a fixed daily limit (0 = no limit).</summary>
public sealed class EmbeddingQuota(int dailyLimit, IClock clock)
{
    private readonly Lock gate = new();
    private DateOnly day;
    private int used;

    public int DailyLimit => dailyLimit;

    public int UsedToday
    {
        get
        {
            lock (gate)
            {
                return DateOnly.FromDateTime(clock.UtcNow.UtcDateTime) == day ? used : 0;
            }
        }
    }

    public bool TryReserve(int texts)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(texts);
        if (dailyLimit == 0)
        {
            return true;
        }

        lock (gate)
        {
            var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
            if (today != day)
            {
                day = today;
                used = 0;
            }

            if (used + texts > dailyLimit)
            {
                return false;
            }

            used += texts;
            return true;
        }
    }
}
