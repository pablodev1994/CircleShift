using System.Text.Json.Serialization;

namespace CircleShift.Api.Errors;

/// <summary>
/// The error envelope every <c>/api/v1</c> failure uses. <see cref="Code"/> is
/// stable for clients; <see cref="RequestId"/> matches the server logs.
/// </summary>
public sealed record ApiError(
    string Code,
    string Message,
    string RequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string[]>? Details = null);

public static class ApiErrors
{
    public static ApiError For(HttpContext context, string code, string message, IReadOnlyDictionary<string, string[]>? details = null) =>
        new(code, message, context.TraceIdentifier, details);

    public static Task WriteAsync(HttpContext context, int status, string code, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(For(context, code, message));
    }

    /// <summary>Maps a domain rule code to an HTTP status.</summary>
    public static int StatusFor(string code) => code switch
    {
        _ when code.EndsWith(".not_found", StringComparison.Ordinal) => StatusCodes.Status404NotFound,
        "exchange.post_not_found" or "conversation.exchange_not_found" or "matches.post_not_found" or "matches.candidate_not_found"
            or "report.target_not_found" or "moderation.case_not_found" => StatusCodes.Status404NotFound,
        "report.limit_reached" => StatusCodes.Status429TooManyRequests,
        "account.email_taken" or "role.already_open" or "role.already_verified" or "role.revoked" or "role.admin_exists" or "role.last_admin"
            or "post.stale_version" or "post.invalid_transition" or "post.not_editable" or "post.profile_hidden" or "post.limit_reached"
            or "exchange.stale_version" or "exchange.invalid_transition" or "exchange.expired" or "exchange.already_open"
            or "exchange.limit_reached" or "exchange.profile_hidden" or "exchange.unavailable"
            or "session.conflict" or "session.outside_availability" or "session.stale_revision" or "session.invalid_transition"
            or "session.already_started" or "session.not_finished" or "credits.insufficient" or "matches.post_not_published"
            or "conversation.exchange_not_agreed" or "conversation.closed" or "conversation.unavailable"
            or "message.delivery_id_reused" or "message.busy"
            or "moderation.stale_version" or "moderation.already_decided"
            or "appeal.not_appealable" or "appeal.already_filed" or "appeal.already_decided"
            or "circle.name_taken" or "circle.limit_reached" or "circle.profile_hidden" or "circle.organizer_cannot_leave" or "circle.busy"
            or "event.full" or "event.cancelled" or "event.already_started" or "event.stale_version"
            => StatusCodes.Status409Conflict,
        "role.self_verification" or "exchange.not_allowed"
            or "moderation.conflict_of_interest" or "appeal.same_moderator"
            or "circle.not_organizer" or "circle.members_only" => StatusCodes.Status403Forbidden,
        _ => StatusCodes.Status422UnprocessableEntity,
    };
}
