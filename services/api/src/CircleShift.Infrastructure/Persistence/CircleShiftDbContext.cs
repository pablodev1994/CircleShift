using CircleShift.Domain.Accounts;
using CircleShift.Domain.Circles;
using CircleShift.Domain.Availability;
using CircleShift.Domain.Credits;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Matching;
using CircleShift.Domain.Members;
using CircleShift.Domain.Messaging;
using CircleShift.Domain.Moderation;
using CircleShift.Domain.Posts;
using CircleShift.Domain.Sessions;
using CircleShift.Domain.Skills;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Infrastructure.Persistence;

public sealed class CircleShiftDbContext(DbContextOptions<CircleShiftDbContext> options) : DbContext(options)
{
    public DbSet<Member> Members => Set<Member>();

    public DbSet<Skill> Skills => Set<Skill>();

    public DbSet<MemberAccount> Accounts => Set<MemberAccount>();

    public DbSet<RoleGrant> RoleGrants => Set<RoleGrant>();

    public DbSet<MemberBlock> MemberBlocks => Set<MemberBlock>();

    public DbSet<Post> Posts => Set<Post>();

    public DbSet<AvailabilityWindow> AvailabilityWindows => Set<AvailabilityWindow>();

    public DbSet<Exchange> Exchanges => Set<Exchange>();

    public DbSet<ExchangeEvent> ExchangeEvents => Set<ExchangeEvent>();

    public DbSet<ExchangeSession> Sessions => Set<ExchangeSession>();

    public DbSet<SessionBooking> SessionBookings => Set<SessionBooking>();

    public DbSet<CompletionConfirmation> CompletionConfirmations => Set<CompletionConfirmation>();

    public DbSet<CreditJournal> CreditJournals => Set<CreditJournal>();

    public DbSet<CreditEntry> CreditEntries => Set<CreditEntry>();

    public DbSet<PostEmbedding> PostEmbeddings => Set<PostEmbedding>();

    public DbSet<EmbeddingJob> EmbeddingJobs => Set<EmbeddingJob>();

    public DbSet<MatchFeedback> MatchFeedback => Set<MatchFeedback>();

    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<ConversationMember> ConversationMembers => Set<ConversationMember>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<MessageOutboxEntry> MessageOutbox => Set<MessageOutboxEntry>();

    public DbSet<ModerationCase> ModerationCases => Set<ModerationCase>();

    public DbSet<ModerationReport> ModerationReports => Set<ModerationReport>();

    public DbSet<ModerationSuggestion> ModerationSuggestions => Set<ModerationSuggestion>();

    public DbSet<ModerationAppeal> ModerationAppeals => Set<ModerationAppeal>();

    public DbSet<Circle> Circles => Set<Circle>();

    public DbSet<CircleMembership> CircleMemberships => Set<CircleMembership>();

    public DbSet<CircleEvent> CircleEvents => Set<CircleEvent>();

    public DbSet<EventReservation> EventReservations => Set<EventReservation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CircleShiftDbContext).Assembly);
}
