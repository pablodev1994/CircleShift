using CircleShift.Domain;
using CircleShift.Domain.Posts;

namespace CircleShift.Tests.Domain;

public sealed class PostTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid SkillId = Guid.Parse("0f4b1c1e-7e4a-4a55-9d0b-3a5a2f0c9a11");

    private static PostContent Content(
        string title = "Bike tune-up help",
        string? body = "I can show you how to adjust brakes.",
        int minutes = 45,
        PostKind kind = PostKind.Offer) =>
        new(kind, SkillId, title, body, minutes);

    private static Post NewDraft() => Post.Draft(Guid.NewGuid(), Guid.NewGuid(), Content(), Now);

    [Fact]
    public void A_new_post_is_a_version_1_draft_with_trimmed_content()
    {
        var post = Post.Draft(Guid.NewGuid(), Guid.NewGuid(), Content("  Bike tune-up help ", " Line one\r\nLine two "), Now);

        Assert.Equal(PostStatus.Draft, post.Status);
        Assert.Equal(1, post.Version);
        Assert.Equal("Bike tune-up help", post.Title);
        Assert.Equal("Line one\nLine two", post.Body);
        Assert.Null(post.PublishedAt);
        Assert.Null(post.ArchivedAt);
    }

    [Fact]
    public void Publishing_and_archiving_move_forward_and_bump_the_version()
    {
        var post = NewDraft();

        post.Publish(1, Now.AddMinutes(5));
        Assert.Equal(PostStatus.Published, post.Status);
        Assert.Equal(2, post.Version);
        Assert.Equal(Now.AddMinutes(5), post.PublishedAt);

        post.Archive(2, Now.AddMinutes(10));
        Assert.Equal(PostStatus.Archived, post.Status);
        Assert.Equal(3, post.Version);
        Assert.Equal(Now.AddMinutes(10), post.ArchivedAt);
    }

    [Fact]
    public void A_draft_can_be_archived_without_being_published()
    {
        var post = NewDraft();

        post.Archive(1, Now);

        Assert.Equal(PostStatus.Archived, post.Status);
        Assert.Null(post.PublishedAt);
    }

    [Fact]
    public void Published_posts_cannot_be_published_again_and_archived_posts_are_final()
    {
        var post = NewDraft();
        post.Publish(1, Now);

        Assert.Equal("post.invalid_transition", Assert.Throws<DomainException>(() => post.Publish(2, Now)).Code);

        post.Archive(2, Now);
        Assert.Equal("post.invalid_transition", Assert.Throws<DomainException>(() => post.Publish(3, Now)).Code);
        Assert.Equal("post.invalid_transition", Assert.Throws<DomainException>(() => post.Archive(3, Now)).Code);
        Assert.Equal("post.not_editable", Assert.Throws<DomainException>(() => post.Edit(3, Content(), Now)).Code);
    }

    [Fact]
    public void Editing_a_published_post_keeps_it_published()
    {
        var post = NewDraft();
        post.Publish(1, Now);

        post.Edit(2, Content("Brake and gear tune-up", minutes: 60, kind: PostKind.Request), Now.AddHours(1));

        Assert.Equal(PostStatus.Published, post.Status);
        Assert.Equal(3, post.Version);
        Assert.Equal(PostKind.Request, post.Kind);
        Assert.Equal(60, post.SessionMinutes);
        Assert.Equal(Now, post.PublishedAt);
        Assert.Equal(Now.AddHours(1), post.UpdatedAt);
    }

    [Fact]
    public void A_stale_version_changes_nothing()
    {
        var post = NewDraft();

        Assert.Equal("post.stale_version", Assert.Throws<DomainException>(() => post.Edit(2, Content("Other title"), Now)).Code);
        Assert.Equal("post.stale_version", Assert.Throws<DomainException>(() => post.Publish(0, Now)).Code);
        Assert.Equal("post.stale_version", Assert.Throws<DomainException>(() => post.Archive(5, Now)).Code);
        Assert.Equal(PostStatus.Draft, post.Status);
        Assert.Equal("Bike tune-up help", post.Title);
        Assert.Equal(1, post.Version);
    }

    [Theory]
    [InlineData("Hi", null, 45, "post.title_length")]
    [InlineData("Two\nlines", null, 45, "post.title_invalid")]
    [InlineData("Valid title", "bell\u0007", 45, "post.body_invalid")]
    [InlineData("Valid title", null, 0, "post.session_minutes_invalid")]
    [InlineData("Valid title", null, 50, "post.session_minutes_invalid")]
    [InlineData("Valid title", null, 195, "post.session_minutes_invalid")]
    public void Invalid_content_is_rejected(string title, string? body, int minutes, string code)
    {
        var error = Assert.Throws<DomainException>(() => Post.Draft(Guid.NewGuid(), Guid.NewGuid(), Content(title, body, minutes), Now));
        Assert.Equal(code, error.Code);
    }

    [Fact]
    public void Long_bodies_and_titles_are_rejected_at_the_limit_plus_one()
    {
        Assert.Equal(
            "post.title_length",
            Assert.Throws<DomainException>(() => Post.Draft(Guid.NewGuid(), Guid.NewGuid(), Content(new string('t', Post.TitleMaxLength + 1)), Now)).Code);
        Assert.Equal(
            "post.body_length",
            Assert.Throws<DomainException>(() => Post.Draft(Guid.NewGuid(), Guid.NewGuid(), Content(body: new string('b', Post.BodyMaxLength + 1)), Now)).Code);

        var longest = Post.Draft(Guid.NewGuid(), Guid.NewGuid(), Content(new string('t', Post.TitleMaxLength), new string('b', Post.BodyMaxLength), 180), Now);
        Assert.Equal(Post.BodyMaxLength, longest.Body.Length);
    }

    [Fact]
    public void A_post_needs_an_author_and_a_skill()
    {
        Assert.Equal("post.author_required", Assert.Throws<DomainException>(() => Post.Draft(Guid.NewGuid(), Guid.Empty, Content(), Now)).Code);
        Assert.Equal(
            "post.skill_required",
            Assert.Throws<DomainException>(() => Post.Draft(Guid.NewGuid(), Guid.NewGuid(), Content() with { SkillId = Guid.Empty }, Now)).Code);
    }
}
