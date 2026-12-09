using CircleShift.Domain.Matching;
using CircleShift.Domain.Posts;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Infrastructure.Embeddings;

/// <summary>
/// Adds re-embedding jobs to the unit of work that changes a post, so the job
/// commits (or rolls back) together with the change.
/// </summary>
public static class EmbeddingOutbox
{
    /// <summary>
    /// Asks for <paramref name="post"/> to be (re-)embedded — or, for a post that
    /// is no longer published, for its vectors to be removed. Does nothing when
    /// a pending job for the same text already exists.
    /// </summary>
    public static async Task EnqueueAsync(CircleShiftDbContext db, Post post, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var hash = EmbeddingText.HashForPost(post.Title, post.Body);
        var queued = db.EmbeddingJobs.Local.Any(job => job.PostId == post.Id && job.ContentHash == hash && job.Status == EmbeddingJobStatus.Pending)
            || await db.EmbeddingJobs.AnyAsync(
                job => job.PostId == post.Id && job.ContentHash == hash && job.Status == EmbeddingJobStatus.Pending,
                cancellationToken);
        if (!queued)
        {
            db.EmbeddingJobs.Add(EmbeddingJob.For(post.Id, hash, now));
        }
    }
}
