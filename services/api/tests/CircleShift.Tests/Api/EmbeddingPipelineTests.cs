using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Domain.Matching;
using CircleShift.Infrastructure.Embeddings;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Seeding;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Tests.Api;

/// <summary>
/// The re-embedding outbox end to end: post changes queue jobs in the same
/// save, the worker embeds only current text, matches switch between stored
/// vectors and keywords per pair, and an outage never touches eligibility.
/// </summary>
public sealed class EmbeddingPipelineTests(EmbeddingApiFactory factory) : IClassFixture<EmbeddingApiFactory>
{
    private const string Model = "mock-hash-v1@256";

    [Fact]
    public async Task Post_changes_queue_one_job_per_text_and_the_worker_embeds_only_the_current_text()
    {
        factory.Embeddings.FailWith = null;
        await SeedCatalogAsync();
        var (author, _) = await MemberAsync("queue");
        var postId = await PostAsync(author, "offer", "meditation", "Morning meditation", "Ten quiet minutes.", publish: false);

        // Drafts are not embedded.
        Assert.Empty(await JobsAsync(postId));

        await Ok(author.PostAsync($"/api/v1/posts/{postId}/publish", new { version = 1 }));
        await Ok(EditAsync(author, postId, 2, "Evening meditation", "Ten quiet minutes.", 60));
        // Same text again (only the session length changes): no second job for it.
        await Ok(EditAsync(author, postId, 3, "Evening meditation", "Ten quiet minutes.", 45));

        var jobs = await JobsAsync(postId);
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, job => Assert.Equal(EmbeddingJobStatus.Pending, job.Status));
        var currentHash = EmbeddingText.HashForPost("Evening meditation", "Ten quiet minutes.");
        Assert.Single(jobs, job => job.ContentHash == currentHash);

        var callsBefore = factory.Embeddings.Calls;
        await DrainAsync();

        jobs = await JobsAsync(postId);
        Assert.Equal(EmbeddingJobStatus.Done, Assert.Single(jobs, job => job.ContentHash == currentHash).Status);
        Assert.Equal(EmbeddingJobStatus.Skipped, Assert.Single(jobs, job => job.ContentHash != currentHash).Status);
        var vector = Assert.Single(await VectorsAsync(postId));
        Assert.Equal(Model, vector.ModelVersion);
        Assert.Equal(currentHash, vector.ContentHash);
        Assert.Equal(new MockEmbeddingProvider(256).Embed(EmbeddingText.ForPost("Evening meditation", "Ten quiet minutes.")), vector.Vector);
        Assert.Equal(callsBefore + 1, factory.Embeddings.Calls);

        // Nothing left to do for this post, and a backfill finds nothing missing.
        await DrainAsync();
        await factory.WithServiceAsync<int, EmbeddingRefresher>(refresher => refresher.EnqueueMissingAsync());
        Assert.DoesNotContain(await JobsAsync(postId), job => job.Status == EmbeddingJobStatus.Pending);

        // Back to the earlier text: the job runs and replaces the vector.
        await Ok(EditAsync(author, postId, 4, "Morning meditation", "Ten quiet minutes.", 45));
        await DrainAsync();
        Assert.Equal(EmbeddingText.HashForPost("Morning meditation", "Ten quiet minutes."), Assert.Single(await VectorsAsync(postId)).ContentHash);
    }

    [Fact]
    public async Task Matches_use_stored_vectors_only_while_they_match_the_text()
    {
        factory.Embeddings.FailWith = null;
        await SeedCatalogAsync();
        var (me, _) = await MemberAsync("sem-me");
        var mine = await PostAsync(me, "request", "portrait-photography", "Studio portrait lighting", "Softboxes and natural light.");
        var (first, _) = await MemberAsync("sem-first");
        var firstPost = await PostAsync(first, "offer", "portrait-photography", "Portraits with studio lights", "Softbox setups.");
        var (second, _) = await MemberAsync("sem-second");
        var secondPost = await PostAsync(second, "offer", "photo-editing", "Retouching portraits", null);

        // Before the worker runs: keywords only.
        var before = await MatchesAsync(me, mine);
        Assert.Equal("keyword-v1", before.GetProperty("modelVersion").GetString());
        Assert.Equal(Model, before.GetProperty("embeddingModel").GetString());
        Assert.All(Items(before), item => Assert.Equal("keyword", item.GetProperty("similaritySource").GetString()));

        await DrainAsync();
        var after = await MatchesAsync(me, mine);
        Assert.Equal($"semantic-v1+{Model}", after.GetProperty("modelVersion").GetString());
        Assert.Equal(2, after.GetProperty("eligible").GetInt32());
        Assert.All(Items(after), item => Assert.Equal("embedding", item.GetProperty("similaritySource").GetString()));

        // The compatibility component is exactly the documented formula over the mock vectors.
        var mock = new MockEmbeddingProvider(256);
        var similarity = EmbeddingText.Similarity(
            mock.Embed(EmbeddingText.ForPost("Studio portrait lighting", "Softboxes and natural light.")),
            mock.Embed(EmbeddingText.ForPost("Portraits with studio lights", "Softbox setups.")));
        var firstItem = Item(after, firstPost);
        Assert.Equal(
            Math.Round(MatchScore.SameSkillCredit + (MatchScore.KeywordCredit * similarity), 4, MidpointRounding.AwayFromZero),
            firstItem.GetProperty("components").GetProperty("compatibility").GetDouble());
        // Reasons still name only words both posts really contain.
        var keywords = firstItem.GetProperty("reasons").EnumerateArray()
            .Single(reason => reason.GetProperty("code").GetString() == "shared_keywords")
            .GetProperty("keywords").EnumerateArray().Select(keyword => keyword.GetString()).ToList();
        Assert.Equal(["studio"], keywords);

        // Editing a candidate makes its vector stale: that pair falls back to keywords until the worker catches up.
        await Ok(EditAsync(first, firstPost, 2, "Portraits with studio lights", "Softbox and beauty dish setups.", 60, kind: "offer", skill: "portrait-photography"));
        var stale = await MatchesAsync(me, mine);
        Assert.Equal("keyword", Item(stale, firstPost).GetProperty("similaritySource").GetString());
        Assert.Equal("embedding", Item(stale, secondPost).GetProperty("similaritySource").GetString());
        Assert.Equal(2, stale.GetProperty("eligible").GetInt32());
        await DrainAsync();
        Assert.Equal("embedding", Item(await MatchesAsync(me, mine), firstPost).GetProperty("similaritySource").GetString());

        // Archiving removes the post from matches at once and its vectors in the next round.
        await Ok(second.PostAsync($"/api/v1/posts/{secondPost}/archive", new { version = 2 }));
        Assert.Equal(1, (await MatchesAsync(me, mine)).GetProperty("eligible").GetInt32());
        Assert.Single(await VectorsAsync(secondPost));
        await DrainAsync();
        Assert.Empty(await VectorsAsync(secondPost));
    }

    [Fact]
    public async Task A_model_outage_retries_with_backoff_and_never_changes_who_is_eligible()
    {
        await SeedCatalogAsync();
        factory.Embeddings.FailWith = "timeout";
        var (me, meId) = await MemberAsync("down-me");
        var mine = await PostAsync(me, "request", "home-cooking", "Sourdough starter rescue", "My starter is sluggish.");
        var (helper, _) = await MemberAsync("down-helper");
        var helperPost = await PostAsync(helper, "offer", "home-cooking", "Sourdough starter care", "Feeding schedules.");
        var (blocker, _) = await MemberAsync("down-blocker");
        var blockerPost = await PostAsync(blocker, "offer", "home-cooking", "Sourdough starter rescue", "My starter is sluggish.");
        Assert.Equal(HttpStatusCode.NoContent, (await blocker.PutAsync($"/api/v1/members/me/blocks/{meId}")).StatusCode);

        await DrainAsync();
        var job = Assert.Single(await JobsAsync(helperPost));
        Assert.Equal(EmbeddingJobStatus.Pending, job.Status);
        Assert.Equal(1, job.Attempts);
        Assert.Equal("timeout", job.LastError);
        Assert.True(job.NextAttemptAt > factory.Clock.UtcNow);

        var down = await MatchesAsync(me, mine);
        Assert.Equal("keyword-v1", down.GetProperty("modelVersion").GetString());
        Assert.Equal([helperPost], Items(down).Select(item => item.GetProperty("post").GetProperty("id").GetGuid()));

        // Not due yet: the next round leaves it alone.
        await DrainAsync();
        Assert.Equal(1, Assert.Single(await JobsAsync(helperPost)).Attempts);

        // After the backoff the last attempt fails too, and the job gives up.
        factory.Clock.Advance(EmbeddingJob.Backoff(1) + TimeSpan.FromSeconds(1));
        await DrainAsync();
        job = Assert.Single(await JobsAsync(helperPost));
        Assert.Equal(EmbeddingJobStatus.Failed, job.Status);
        Assert.Equal(EmbeddingApiFactory.MaxAttempts, job.Attempts);
        Assert.Empty(await VectorsAsync(helperPost));

        // The model is back: the backfill re-queues what is missing, and ranking turns semantic.
        factory.Embeddings.FailWith = null;
        Assert.True(await factory.WithServiceAsync<int, EmbeddingRefresher>(refresher => refresher.EnqueueMissingAsync()) >= 3);
        await DrainAsync();
        Assert.Single(await VectorsAsync(helperPost));
        Assert.Single(await VectorsAsync(blockerPost));

        var up = await MatchesAsync(me, mine);
        Assert.StartsWith("semantic-v1+", up.GetProperty("modelVersion").GetString(), StringComparison.Ordinal);
        // The blocker's post has the very same text as mine, yet stays out.
        Assert.Equal([helperPost], Items(up).Select(item => item.GetProperty("post").GetProperty("id").GetGuid()));
        Assert.Equal(1, up.GetProperty("eligible").GetInt32());
    }

    [Fact]
    public async Task Vectors_of_another_model_are_ignored()
    {
        factory.Embeddings.FailWith = null;
        await SeedCatalogAsync();
        var (me, _) = await MemberAsync("other-model-me");
        var mine = await PostAsync(me, "request", "meditation", "Breathing practice", null);
        var (peer, _) = await MemberAsync("other-model-peer");
        var peerPost = await PostAsync(peer, "offer", "meditation", "Breathing practice", null);
        await factory.WithServiceAsync<int, CircleShiftDbContext>(async db =>
        {
            var hash = EmbeddingText.HashForPost("Breathing practice", null);
            db.PostEmbeddings.Add(PostEmbedding.Create(mine, "http:other@3", hash, [1, 0, 0], factory.Clock.UtcNow));
            db.PostEmbeddings.Add(PostEmbedding.Create(peerPost, "http:other@3", hash, [1, 0, 0], factory.Clock.UtcNow));
            return await db.SaveChangesAsync();
        });

        var body = await MatchesAsync(me, mine);
        Assert.Equal("keyword-v1", body.GetProperty("modelVersion").GetString());
        Assert.Equal("keyword", Item(body, peerPost).GetProperty("similaritySource").GetString());
    }

    private Task DrainAsync() =>
        factory.WithServiceAsync<EmbeddingRunResult, EmbeddingRefresher>(refresher => refresher.DrainAsync());

    private Task<List<EmbeddingJob>> JobsAsync(Guid postId) =>
        factory.WithServiceAsync<List<EmbeddingJob>, CircleShiftDbContext>(db =>
            db.EmbeddingJobs.AsNoTracking().Where(job => job.PostId == postId).ToListAsync());

    private Task<List<PostEmbedding>> VectorsAsync(Guid postId) =>
        factory.WithServiceAsync<List<PostEmbedding>, CircleShiftDbContext>(db =>
            db.PostEmbeddings.AsNoTracking().Where(embedding => embedding.PostId == postId).ToListAsync());

    private static async Task<JsonElement> MatchesAsync(ApiSession member, Guid postId)
    {
        var response = await member.Client.GetAsync($"/api/v1/matches?postId={postId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<JsonElement> Items(JsonElement body) => [.. body.GetProperty("items").EnumerateArray()];

    private static JsonElement Item(JsonElement body, Guid postId) =>
        Items(body).Single(item => item.GetProperty("post").GetProperty("id").GetGuid() == postId);

    private static async Task Ok(Task<HttpResponseMessage> request) => Assert.Equal(HttpStatusCode.OK, (await request).StatusCode);

    private static Task<HttpResponseMessage> EditAsync(
        ApiSession author,
        Guid postId,
        int version,
        string title,
        string? body,
        int sessionMinutes,
        string kind = "offer",
        string skill = "meditation") =>
        author.PutAsync($"/api/v1/posts/{postId}", new { kind, skill, title, body, sessionMinutes, version });

    private Task SeedCatalogAsync() =>
        factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));

    private async Task<(ApiSession Session, Guid Id)> MemberAsync(string prefix)
    {
        var session = factory.NewSession();
        var name = $"Embed {prefix}";
        var id = await session.RegisterAsync($"{prefix}-{Guid.NewGuid():N}@example.org", name);
        await session.SetProfileAsync(name, "members");
        return (session, id);
    }

    private static async Task<Guid> PostAsync(ApiSession author, string kind, string skill, string title, string? body, bool publish = true)
    {
        var response = await author.PostAsync("/api/v1/posts", new { kind, skill, title, body, sessionMinutes = 60, publish });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
