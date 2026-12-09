using CircleShift.Application.Abstractions;
using CircleShift.Domain.Matching;
using CircleShift.Domain.Posts;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Embeddings;

/// <summary>
/// Works through the re-embedding outbox. One round claims due jobs (row locks
/// with SKIP LOCKED, so several workers never take the same job), then — outside
/// any transaction — embeds the current text of each still-published post with
/// one model call and stores the vector under the provider's model version.
/// Jobs whose text was edited again are skipped (the newer job covers it), a
/// vector already made from the same text is reused, and unpublished posts lose
/// their vectors. A model outage leaves the jobs pending with backoff; ranking
/// keeps working on keywords meanwhile.
/// </summary>
public sealed class EmbeddingRefresher(
    CircleShiftDbContext db,
    IEmbeddingProvider provider,
    EmbeddingOptions options,
    IClock clock,
    ILogger<EmbeddingRefresher> logger)
{
    public async Task<EmbeddingRunResult> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var jobs = await ClaimAsync(cancellationToken);
        if (jobs.Count == 0)
        {
            return EmbeddingRunResult.Empty;
        }

        var now = clock.UtcNow;
        var postIds = jobs.Select(job => job.PostId).Distinct().ToList();
        var posts = await db.Posts.AsNoTracking()
            .Where(post => postIds.Contains(post.Id))
            .ToDictionaryAsync(post => post.Id, cancellationToken);
        var stored = await db.PostEmbeddings
            .Where(embedding => postIds.Contains(embedding.PostId))
            .ToListAsync(cancellationToken);

        int skipped = 0, reused = 0, removed = 0;
        var work = new List<(Guid PostId, string Hash, string Text, List<EmbeddingJob> Jobs)>();
        foreach (var group in jobs.GroupBy(job => job.PostId))
        {
            if (!posts.TryGetValue(group.Key, out var post) || post.Status != PostStatus.Published)
            {
                var stale = stored.Where(embedding => embedding.PostId == group.Key).ToList();
                db.PostEmbeddings.RemoveRange(stale);
                removed += stale.Count;
                skipped += SkipAll(group, now);
                continue;
            }

            var text = EmbeddingText.ForPost(post.Title, post.Body);
            var hash = EmbeddingText.Hash(text);
            skipped += SkipAll(group.Where(job => job.ContentHash != hash), now);
            var current = group.Where(job => job.ContentHash == hash).ToList();
            if (current.Count == 0)
            {
                continue;
            }

            if (stored.Any(embedding => embedding.PostId == post.Id && embedding.ModelVersion == provider.ModelVersion && embedding.ContentHash == hash))
            {
                current.ForEach(job => job.Complete(now));
                reused += current.Count;
                continue;
            }

            work.Add((post.Id, hash, text, current));
        }

        int embedded = 0, retried = 0, failed = 0;
        string? error = null;
        if (work.Count > 0)
        {
            try
            {
                var vectors = await provider.EmbedAsync([.. work.Select(item => item.Text)], cancellationToken);
                if (vectors.Count != work.Count)
                {
                    throw new EmbeddingUnavailableException(EmbeddingErrorCodes.InvalidOutput, "The provider returned a different number of vectors.");
                }

                now = clock.UtcNow;
                for (var i = 0; i < work.Count; i++)
                {
                    var (postId, hash, _, itemJobs) = work[i];
                    var existing = stored.SingleOrDefault(embedding => embedding.PostId == postId && embedding.ModelVersion == provider.ModelVersion);
                    if (existing is null)
                    {
                        db.PostEmbeddings.Add(PostEmbedding.Create(postId, provider.ModelVersion, hash, vectors[i], now));
                    }
                    else
                    {
                        existing.Replace(hash, vectors[i], now);
                    }

                    itemJobs.ForEach(job => job.Complete(now));
                    embedded++;
                }
            }
            catch (EmbeddingUnavailableException unavailable)
            {
                error = unavailable.Code;
                now = clock.UtcNow;
                foreach (var job in work.SelectMany(item => item.Jobs))
                {
                    job.Fail(unavailable.Code, now, options.MaxAttempts, EmbeddingJob.Backoff(job.Attempts));
                    if (job.Status == EmbeddingJobStatus.Failed)
                    {
                        failed++;
                    }
                    else
                    {
                        retried++;
                    }
                }
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another worker stored a vector for the same post meanwhile. The
            // claimed jobs stay pending and come back when their lease ends.
            db.ChangeTracker.Clear();
            logger.LogWarning("Embedding round for {Count} jobs lost a write race; the jobs will be retried", jobs.Count);
            return new EmbeddingRunResult(jobs.Count, 0, 0, 0, 0, jobs.Count, 0, null);
        }

        var result = new EmbeddingRunResult(jobs.Count, embedded, reused, skipped, removed, retried, failed, error);
        logger.LogInformation(
            "Embedding round with {Model}: {Claimed} claimed, {Embedded} embedded, {Reused} reused, {Skipped} skipped, {Removed} vectors removed, {Retried} to retry, {Failed} failed, error {Error}",
            provider.ModelVersion,
            result.Claimed,
            result.Embedded,
            result.Reused,
            result.Skipped,
            result.Removed,
            result.Retried,
            result.Failed,
            result.Error ?? "none");
        return result;
    }

    /// <summary>Runs rounds until a round finds fewer due jobs than a full batch (or <paramref name="maxRounds"/>).</summary>
    public async Task<EmbeddingRunResult> DrainAsync(int maxRounds = 1000, CancellationToken cancellationToken = default)
    {
        var total = EmbeddingRunResult.Empty;
        for (var round = 0; round < maxRounds; round++)
        {
            var result = await RunOnceAsync(cancellationToken);
            total += result;
            if (result.Claimed < options.BatchSize)
            {
                break;
            }
        }

        return total;
    }

    /// <summary>
    /// Queues every published post that has no vector of its current text under
    /// the configured model — after switching models, or to recover from jobs
    /// that failed for good. Returns how many jobs were added.
    /// </summary>
    public async Task<int> EnqueueMissingAsync(CancellationToken cancellationToken = default)
    {
        var model = provider.ModelVersion;
        var posts = await db.Posts.AsNoTracking()
            .Where(post => post.Status == PostStatus.Published)
            .Select(post => new { post.Id, post.Title, post.Body })
            .ToListAsync(cancellationToken);
        var current = (await db.PostEmbeddings.AsNoTracking()
                .Where(embedding => embedding.ModelVersion == model)
                .Select(embedding => new { embedding.PostId, embedding.ContentHash })
                .ToListAsync(cancellationToken))
            .Select(embedding => (embedding.PostId, embedding.ContentHash))
            .ToHashSet();
        var pending = (await db.EmbeddingJobs.AsNoTracking()
                .Where(job => job.Status == EmbeddingJobStatus.Pending)
                .Select(job => new { job.PostId, job.ContentHash })
                .ToListAsync(cancellationToken))
            .Select(job => (job.PostId, job.ContentHash))
            .ToHashSet();

        var now = clock.UtcNow;
        var missing = posts
            .Select(post => (post.Id, Hash: EmbeddingText.HashForPost(post.Title, post.Body)))
            .Where(key => !current.Contains(key) && !pending.Contains(key))
            .ToList();
        if (missing.Count == 0)
        {
            return 0;
        }

        if (!db.Database.IsRelational())
        {
            missing.ForEach(key => db.EmbeddingJobs.Add(EmbeddingJob.For(key.Id, key.Hash, now)));
            await db.SaveChangesAsync(cancellationToken);
            return missing.Count;
        }

        // Another backfill, the worker or a post edit may queue the same job
        // meanwhile; the pending-job unique index decides and losers add nothing.
        Guid[] ids = [.. missing.Select(_ => Guid.NewGuid())];
        Guid[] postIds = [.. missing.Select(key => key.Id)];
        string[] hashes = [.. missing.Select(key => key.Hash)];
        return await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO embedding_jobs (id, post_id, content_hash, status, attempts, created_at, next_attempt_at)
            SELECT job.id, job.post_id, job.content_hash, 'pending', 0, {now}, {now}
            FROM unnest({ids}, {postIds}, {hashes}) AS job(id, post_id, content_hash)
            WHERE EXISTS (SELECT 1 FROM posts WHERE posts.id = job.post_id AND posts.status = 'published')
            ON CONFLICT (post_id, content_hash) WHERE status = 'pending' DO NOTHING
            """,
            cancellationToken);
    }

    private async Task<List<EmbeddingJob>> ClaimAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var leaseUntil = now.AddSeconds(options.LeaseSeconds);
        if (!db.Database.IsRelational())
        {
            var due = await db.EmbeddingJobs
                .Where(job => job.Status == EmbeddingJobStatus.Pending && job.NextAttemptAt <= now)
                .OrderBy(job => job.NextAttemptAt)
                .ThenBy(job => job.Id)
                .Take(options.BatchSize)
                .ToListAsync(cancellationToken);
            due.ForEach(job => job.Claim(leaseUntil));
            await db.SaveChangesAsync(cancellationToken);
            return due;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await db.EmbeddingJobs
            .FromSql($"""
                SELECT * FROM embedding_jobs
                WHERE status = 'pending' AND next_attempt_at <= {now}
                ORDER BY next_attempt_at, id
                LIMIT {options.BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        claimed.ForEach(job => job.Claim(leaseUntil));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }

    private static int SkipAll(IEnumerable<EmbeddingJob> jobs, DateTimeOffset now)
    {
        var count = 0;
        foreach (var job in jobs)
        {
            job.Skip(now);
            count++;
        }

        return count;
    }
}

public sealed record EmbeddingRunResult(
    int Claimed,
    int Embedded,
    int Reused,
    int Skipped,
    int Removed,
    int Retried,
    int Failed,
    string? Error)
{
    public static EmbeddingRunResult Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, null);

    public static EmbeddingRunResult operator +(EmbeddingRunResult left, EmbeddingRunResult right) => new(
        left.Claimed + right.Claimed,
        left.Embedded + right.Embedded,
        left.Reused + right.Reused,
        left.Skipped + right.Skipped,
        left.Removed + right.Removed,
        left.Retried + right.Retried,
        left.Failed + right.Failed,
        right.Error ?? left.Error);
}
