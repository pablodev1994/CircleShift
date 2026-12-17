namespace CircleShift.Api.Http;

/// <summary>
/// Headers every API response carries, also when the API is reached without
/// the staging proxy (which removes these from the upstream answer and sets
/// the same values itself, so they are never sent twice).
/// </summary>
public static class SecurityHeaders
{
    public static IApplicationBuilder UseCircleShiftSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            // Set when the response starts: the exception handler clears headers
            // written earlier before it writes the error envelope.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                // JSON must never be sniffed into HTML or script, whatever a field contains.
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "same-origin";
                return Task.CompletedTask;
            });
            await next(context);
        });
}
