using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Credits;
using CircleShift.Infrastructure.Credits;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// The caller's own time-credit wallet. Credits are minutes; every entry
/// belongs to a balanced, append-only journal, and no route reads another
/// member's wallet.
/// </summary>
[ApiController]
[Route("api/v1/wallet")]
[Produces("application/json")]
public sealed class WalletController(WalletService wallet) : ControllerBase
{
    /// <summary>
    /// Balance, minutes held by booked sessions (as the learner), what is
    /// still free to book, totals, the bootstrap grant and ended sessions that
    /// wait for confirmations before their credits move.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<WalletResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<WalletResponse>> Get(CancellationToken cancellationToken) =>
        Ok(WalletResponse.From(await wallet.GetAsync(User.RequireMemberId(), cancellationToken)));

    /// <summary>The caller's entries, newest first, each with its journal and the balance right after it.</summary>
    [HttpGet("entries")]
    [ProducesResponseType<WalletEntryListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WalletEntryListResponse>> Entries([FromQuery] int? limit, [FromQuery] int? offset, CancellationToken cancellationToken)
    {
        var page = await wallet.ListEntriesAsync(User.RequireMemberId(), limit, offset, cancellationToken);
        return Ok(new WalletEntryListResponse([.. page.Items.Select(WalletEntryResponse.From)], page.Total, page.Limit, page.Offset));
    }

    /// <summary>
    /// Claims the labelled starting credits from the community pool, once per
    /// member: 201 when posted, 200 with the unchanged wallet when already claimed.
    /// </summary>
    [HttpPost("bootstrap")]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<WalletResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<WalletResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<WalletResponse>> ClaimBootstrap(CancellationToken cancellationToken)
    {
        var memberId = User.RequireMemberId();
        var posted = await wallet.ClaimBootstrapAsync(memberId, cancellationToken);
        var view = WalletResponse.From(await wallet.GetAsync(memberId, cancellationToken));
        return posted ? CreatedAtAction(nameof(Get), null, view) : Ok(view);
    }
}

public sealed record BootstrapGrantResponse(Guid JournalId, int Minutes, DateTimeOffset PostedAt);

public sealed record PendingSettlementResponse(
    Guid SessionId,
    Guid ExchangeId,
    int Minutes,
    int DeltaMinutes,
    DateTimeOffset End,
    bool ConfirmedByMe,
    bool ConfirmedByOther);

public sealed record WalletResponse(
    int Balance,
    int Held,
    int Available,
    int Earned,
    int Spent,
    int BootstrapMinutes,
    BootstrapGrantResponse? Bootstrap,
    IReadOnlyList<PendingSettlementResponse> AwaitingConfirmation)
{
    public static WalletResponse From(WalletView view) => new(
        view.Balance,
        view.Held,
        view.Available,
        view.Earned,
        view.Spent,
        Wallet.BootstrapMinutes,
        view.Bootstrap is { } grant ? new BootstrapGrantResponse(grant.JournalId, grant.Minutes, grant.PostedAt) : null,
        [.. view.AwaitingConfirmation.Select(pending => new PendingSettlementResponse(
            pending.SessionId,
            pending.ExchangeId,
            pending.Minutes,
            pending.DeltaMinutes,
            pending.EndAt,
            pending.ConfirmedByMe,
            pending.ConfirmedByOther))]);
}

public sealed record WalletEntryResponse(
    Guid Id,
    Guid JournalId,
    string Kind,
    string PostingType,
    int DeltaMinutes,
    int BalanceAfter,
    string Memo,
    DateTimeOffset PostedAt,
    Guid? SessionId,
    Guid? ExchangeId,
    WalletCounterpart? Counterpart)
{
    public static WalletEntryResponse From(WalletEntryView entry) => new(
        entry.Id,
        entry.JournalId,
        entry.Kind.ToName(),
        entry.PostingType.ToName(),
        entry.DeltaMinutes,
        entry.BalanceAfter,
        entry.Memo,
        entry.PostedAt,
        entry.SessionId,
        entry.ExchangeId,
        entry.Counterpart);
}

public sealed record WalletEntryListResponse(IReadOnlyList<WalletEntryResponse> Items, int Total, int Limit, int Offset);
