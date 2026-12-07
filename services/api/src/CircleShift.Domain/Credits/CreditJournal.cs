using CircleShift.Domain.Sessions;

namespace CircleShift.Domain.Credits;

/// <summary>What a journal records.</summary>
public enum CreditJournalKind
{
    /// <summary>Explicitly labelled starting credits for a new member, issued from the community pool.</summary>
    BootstrapGrant,

    /// <summary>A completed session: the learner spends its minutes and the provider earns them.</summary>
    SessionSettlement,
}

/// <summary>Which side of a journal an entry is.</summary>
public enum PostingType
{
    /// <summary>The community pool gives out bootstrap credits (negative, no member).</summary>
    Issue,

    /// <summary>A member receives bootstrap credits (positive).</summary>
    Grant,

    /// <summary>The learner pays for a session (negative).</summary>
    Spend,

    /// <summary>The provider is paid for a session (positive).</summary>
    Earn,
}

/// <summary>
/// One balanced, append-only posting in the time-credit ledger. Credits are
/// minutes; every journal's entries add up to zero, so credits only move
/// between wallets (or out of the labelled community pool) and are never
/// created silently. A session is settled by at most one journal, and each
/// member receives at most one bootstrap grant.
/// </summary>
public sealed class CreditJournal
{
    /// <summary>The most starting credits a new member can be given: three hour-long sessions.</summary>
    public const int BootstrapMaxMinutes = 180;

    public const int MemoMaxLength = 200;

    private readonly List<CreditEntry> entries = [];

    private CreditJournal()
    {
    }

    public Guid Id { get; private set; }

    public CreditJournalKind Kind { get; private set; }

    /// <summary>The settled session, for <see cref="CreditJournalKind.SessionSettlement"/>.</summary>
    public Guid? SessionId { get; private set; }

    /// <summary>The member who received bootstrap credits, for <see cref="CreditJournalKind.BootstrapGrant"/>.</summary>
    public Guid? GranteeId { get; private set; }

    public string Memo { get; private set; } = string.Empty;

    public DateTimeOffset PostedAt { get; private set; }

    public IReadOnlyList<CreditEntry> Entries => entries;

    /// <summary>
    /// Settles a completed session: the learner spends exactly the session's
    /// minutes and the provider earns the same, in one journal.
    /// </summary>
    public static CreditJournal SettleSession(Guid id, ExchangeSession session, DateTimeOffset now)
    {
        RequireId(id);
        if (session.Status != SessionStatus.Completed)
        {
            throw new DomainException("credits.session_not_completed", "Only sessions both members confirmed can be settled.");
        }

        var journal = new CreditJournal
        {
            Id = id,
            Kind = CreditJournalKind.SessionSettlement,
            SessionId = session.Id,
            Memo = $"Session of {session.Minutes} minutes",
            PostedAt = now.ToUniversalTime(),
        };
        journal.entries.Add(CreditEntry.Post(id, session.LearnerId, PostingType.Spend, -session.Minutes));
        journal.entries.Add(CreditEntry.Post(id, session.ProviderId, PostingType.Earn, session.Minutes));
        return journal;
    }

    /// <summary>Issues labelled starting credits to a member from the community pool.</summary>
    public static CreditJournal BootstrapGrant(Guid id, Guid memberId, int minutes, DateTimeOffset now)
    {
        RequireId(id);
        if (memberId == Guid.Empty)
        {
            throw new DomainException("credits.member_required", "A bootstrap grant needs a member.");
        }

        if (minutes is < 1 or > BootstrapMaxMinutes)
        {
            throw new DomainException("credits.bootstrap_invalid", $"Bootstrap credits are 1-{BootstrapMaxMinutes} minutes.");
        }

        var journal = new CreditJournal
        {
            Id = id,
            Kind = CreditJournalKind.BootstrapGrant,
            GranteeId = memberId,
            Memo = "Bootstrap credits for a new member",
            PostedAt = now.ToUniversalTime(),
        };
        journal.entries.Add(CreditEntry.Post(id, memberId, PostingType.Grant, minutes));
        journal.entries.Add(CreditEntry.Post(id, null, PostingType.Issue, -minutes));
        return journal;
    }

    private static void RequireId(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("credits.ids_required", "A journal needs an id.");
        }
    }
}

/// <summary>
/// One line of a <see cref="CreditJournal"/>: a signed number of minutes for
/// a member's wallet, or for the community pool when <see cref="MemberId"/>
/// is null (only <see cref="PostingType.Issue"/>).
/// </summary>
public sealed class CreditEntry
{
    private CreditEntry()
    {
    }

    public Guid Id { get; private set; }

    public Guid JournalId { get; private set; }

    public Guid? MemberId { get; private set; }

    public PostingType PostingType { get; private set; }

    /// <summary>Positive adds to the wallet, negative takes from it; never zero.</summary>
    public int DeltaMinutes { get; private set; }

    internal static CreditEntry Post(Guid journalId, Guid? memberId, PostingType type, int deltaMinutes) => new()
    {
        Id = Guid.NewGuid(),
        JournalId = journalId,
        MemberId = memberId,
        PostingType = type,
        DeltaMinutes = deltaMinutes,
    };
}

/// <summary>The lower-case names used in the API and the database.</summary>
public static class CreditNames
{
    public static string ToName(this CreditJournalKind kind) => kind switch
    {
        CreditJournalKind.BootstrapGrant => "bootstrap_grant",
        CreditJournalKind.SessionSettlement => "session_settlement",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown journal kind."),
    };

    public static string ToName(this PostingType type) => type switch
    {
        PostingType.Issue => "issue",
        PostingType.Grant => "grant",
        PostingType.Spend => "spend",
        PostingType.Earn => "earn",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown posting type."),
    };

    public static CreditJournalKind ParseKind(string name) =>
        Parse<CreditJournalKind>(name, ToName) ?? throw new InvalidOperationException($"Unknown journal kind '{name}'.");

    public static PostingType ParsePostingType(string name) =>
        Parse<PostingType>(name, ToName) ?? throw new InvalidOperationException($"Unknown posting type '{name}'.");

    private static T? Parse<T>(string name, Func<T, string> toName)
        where T : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<T>())
        {
            if (toName(candidate) == name)
            {
                return candidate;
            }
        }

        return null;
    }
}
