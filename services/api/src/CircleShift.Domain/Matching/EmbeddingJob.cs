namespace CircleShift.Domain.Matching;

/// <summary>
/// An outbox row asking the worker to (re-)embed one post. It is written in
/// the same transaction as the post change, so no edit is ever missed; at most
/// one pending job exists per post and text hash, so repeated saves of the same
/// text are not embedded twice.
/// </summary>
public sealed class EmbeddingJob
{
    public const int ErrorCodeMaxLength = 40;

    private EmbeddingJob()
    {
    }

    public Guid Id { get; private set; }

    public Guid PostId { get; private set; }

    /// <summary>Hash of the post text when the job was written (see <see cref="EmbeddingText"/>).</summary>
    public string ContentHash { get; private set; } = string.Empty;

    public EmbeddingJobStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When a worker may pick the job up next; also the lease end while one is working on it.</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>A short error code from the last failed attempt; never model output or post text.</summary>
    public string? LastError { get; private set; }

    public static EmbeddingJob For(Guid postId, string contentHash, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        PostId = postId,
        ContentHash = contentHash,
        Status = EmbeddingJobStatus.Pending,
        CreatedAt = now,
        NextAttemptAt = now,
    };

    /// <summary>Starts an attempt; the job stays pending but is hidden from other workers until <paramref name="leaseUntil"/>.</summary>
    public void Claim(DateTimeOffset leaseUntil)
    {
        RequirePending();
        Attempts++;
        NextAttemptAt = leaseUntil;
    }

    public void Complete(DateTimeOffset now) => Finish(EmbeddingJobStatus.Done, now, null);

    /// <summary>Nothing to embed: the text changed again (a newer job exists) or the post is no longer published.</summary>
    public void Skip(DateTimeOffset now) => Finish(EmbeddingJobStatus.Skipped, now, null);

    /// <summary>Records a failed attempt; retries later, or gives up after <paramref name="maxAttempts"/>.</summary>
    public void Fail(string errorCode, DateTimeOffset now, int maxAttempts, TimeSpan retryAfter)
    {
        RequirePending();
        var code = errorCode.Length > ErrorCodeMaxLength ? errorCode[..ErrorCodeMaxLength] : errorCode;
        if (Attempts >= maxAttempts)
        {
            Finish(EmbeddingJobStatus.Failed, now, code);
            return;
        }

        LastError = code;
        NextAttemptAt = now + retryAfter;
    }

    /// <summary>Retry delay after <paramref name="attempts"/> failed attempts: 30 s doubling, at most one hour.</summary>
    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(3600, 30 * Math.Pow(2, Math.Max(0, attempts - 1))));

    private void Finish(EmbeddingJobStatus status, DateTimeOffset now, string? error)
    {
        RequirePending();
        Status = status;
        CompletedAt = now;
        LastError = error;
    }

    private void RequirePending()
    {
        if (Status != EmbeddingJobStatus.Pending)
        {
            throw new InvalidOperationException("The embedding job is already finished.");
        }
    }
}

public enum EmbeddingJobStatus
{
    Pending,
    Done,
    Skipped,
    Failed,
}

public static class EmbeddingJobStatusNames
{
    public static string ToName(this EmbeddingJobStatus status) => status switch
    {
        EmbeddingJobStatus.Pending => "pending",
        EmbeddingJobStatus.Done => "done",
        EmbeddingJobStatus.Skipped => "skipped",
        EmbeddingJobStatus.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    public static EmbeddingJobStatus Parse(string name) => name switch
    {
        "pending" => EmbeddingJobStatus.Pending,
        "done" => EmbeddingJobStatus.Done,
        "skipped" => EmbeddingJobStatus.Skipped,
        "failed" => EmbeddingJobStatus.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown embedding job status."),
    };
}
