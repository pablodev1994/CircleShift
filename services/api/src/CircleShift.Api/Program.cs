using CircleShift.Api.Authorization;
using CircleShift.Api.Deployment;
using CircleShift.Api.Errors;
using CircleShift.Api.Health;
using CircleShift.Api.Http;
using CircleShift.Api.Realtime;
using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Accounts;
using CircleShift.Infrastructure;
using CircleShift.Infrastructure.Accounts;
using CircleShift.Infrastructure.Credits;
using CircleShift.Infrastructure.Embeddings;
using CircleShift.Infrastructure.Messaging;
using CircleShift.Infrastructure.Moderation;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Seeding;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var postgres = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
var redis = builder.Configuration.GetConnectionString("Redis")
    ?? throw new InvalidOperationException("ConnectionStrings:Redis is not configured.");

builder.Services.AddCircleShiftInfrastructure(postgres);
builder.Services.AddCircleShiftEmbeddings(builder.Configuration);
builder.Services.AddCircleShiftMessaging(builder.Configuration);
builder.Services.AddCircleShiftModeration(builder.Configuration);
builder.Services.AddCircleShiftAuth(builder.Configuration);
builder.Services
    .AddControllers(options =>
    {
        // Cookie sessions need CSRF protection on every unsafe method.
        options.Filters.Add<CsrfValidationFilter>();

        // The framework's binding messages quote the submitted value; error
        // envelopes name the field only, so caller input is never echoed.
        var messages = options.ModelBindingMessageProvider;
        messages.SetAttemptedValueIsInvalidAccessor((_, field) => $"The value is not valid for {field}.");
        messages.SetNonPropertyAttemptedValueIsInvalidAccessor(_ => "The value is not valid.");
        messages.SetUnknownValueIsInvalidAccessor(field => $"The value is not valid for {field}.");
        messages.SetValueIsInvalidAccessor(_ => "The value is not valid.");
        messages.SetValueMustBeANumberAccessor(field => $"The field {field} must be a number.");
        messages.SetMissingKeyOrValueAccessor(() => "A value is required.");
    })
    // JSON reader messages name .NET types and positions; use the generic text instead.
    .AddJsonOptions(options => options.AllowInputFormatterExceptionMessages = false)
    .ConfigureApiBehaviorOptions(options =>
        options.InvalidModelStateResponseFactory = context =>
        {
            var details = context.ModelState
                .Where(entry => entry.Value is { Errors.Count: > 0 })
                .ToDictionary(
                    entry => entry.Key,
                    entry => entry.Value!.Errors.Select(error => string.IsNullOrEmpty(error.ErrorMessage) ? "Invalid value." : error.ErrorMessage).ToArray());
            return new BadRequestObjectResult(
                ApiErrors.For(context.HttpContext, "request.invalid", "The request body is not valid.", details));
        });
// Messages are stored first and then announced to the hub's connections.
builder.Services.AddSignalR(options => options.MaximumReceiveMessageSize = 16 * 1024);
builder.Services.AddSingleton<IMessageNotifier, SignalRMessageNotifier>();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DomainExceptionHandler>();

// Readiness covers PostgreSQL (source of truth) and Redis (cache and, later,
// the SignalR backplane). Liveness runs no checks at all.
builder.Services.AddHealthChecks()
    .AddDbContextCheck<CircleShiftDbContext>(name: "database", tags: [HealthTags.Ready])
    .AddRedis(redis, name: "redis", tags: [HealthTags.Ready], timeout: TimeSpan.FromSeconds(3));

// Behind a TLS-terminating proxy (staging), trust X-Forwarded-For/-Proto from
// exactly that many proxies so Secure cookies and antiforgery see HTTPS.
// 0 (default) ignores the headers; nothing is trusted unless configured.
var trustedProxyHops = builder.Configuration.GetValue("Deployment:TrustedProxyHops", 0);
if (trustedProxyHops is < 0 or > 5)
{
    throw new InvalidOperationException("Deployment:TrustedProxyHops must be 0-5.");
}

if (trustedProxyHops > 0)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = trustedProxyHops;
        // The proxy's address is not known in advance (container network); the hop count bounds trust.
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

var app = builder.Build();

// A public demo refuses every command (serve included) while its settings
// would be unsafe on the internet. Codes only; see docs/operations/public-demo.md.
var publicDemo = PublicDemoChecks.IsEnabled(Environment.GetEnvironmentVariable(PublicDemoChecks.EnvironmentVariable));
var publicDemoProblems = PublicDemoChecks.Problems(
    app.Configuration,
    app.Environment.IsDevelopment(),
    Environment.GetEnvironmentVariable(PublicDemoChecks.EnvironmentVariable),
    Environment.GetEnvironmentVariable(PublicDemoChecks.DemoPasswordVariable));
if (publicDemoProblems.Count > 0)
{
    foreach (var problem in publicDemoProblems)
    {
        Console.Error.WriteLine($"public_demo: {problem}");
    }

    return 1;
}

// `dotnet CircleShift.Api.dll migrate` applies pending EF Core migrations and
// exits (the staging release step; the API never migrates on start-up).
if (args is ["migrate"])
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CircleShiftDbContext>();
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
    await db.Database.MigrateAsync();
    Console.WriteLine($"Migrations applied: {pending.Count}");
    return 0;
}

// `dotnet run -- seed [--demo-members]` loads the canonical skill catalog
// (and, in Development or on the public demo only, the fictional demo members
// with their persona roles; sign-in accounts too when CIRCLESHIFT_DEMO_PASSWORD
// is set), then exits.
if (args is ["seed", .. var seedOptions])
{
    var includeDemoMembers = seedOptions.Contains("--demo-members");
    if (includeDemoMembers && !app.Environment.IsDevelopment() && !publicDemo)
    {
        Console.Error.WriteLine("Demo members are only seeded in Development or with CIRCLESHIFT_PUBLIC_DEMO=true.");
        return 1;
    }

    var demoPassword = Environment.GetEnvironmentVariable("CIRCLESHIFT_DEMO_PASSWORD");
    await using var scope = app.Services.CreateAsyncScope();
    try
    {
        var result = await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>()
            .SeedAsync(includeDemoMembers, string.IsNullOrEmpty(demoPassword) ? null : demoPassword);
        Console.WriteLine(
            $"Skills added: {result.SkillsAdded}; demo members added: {result.MembersAdded}; " +
            $"demo roles added: {result.RolesAdded}; demo accounts added: {result.AccountsAdded}; " +
            $"demo weekly availabilities added: {result.AvailabilityAdded}");
        if (includeDemoMembers && string.IsNullOrEmpty(demoPassword))
        {
            Console.WriteLine("CIRCLESHIFT_DEMO_PASSWORD is not set, so demo members have no sign-in accounts.");
        }
    }
    catch (DomainException error)
    {
        Console.Error.WriteLine($"CIRCLESHIFT_DEMO_PASSWORD: {error.Message}");
        return 1;
    }

    return 0;
}

// `dotnet run -- reset-demo --yes` empties every table and seeds the demo
// scenario again (catalog, demo members, roles, availability, accounts). Only
// in Development or with CIRCLESHIFT_PUBLIC_DEMO=true, only with --yes and a
// demo password, and never on a database holding non-demo members; all of
// that is checked before anything is deleted. Exit 0 done, 1 refused.
if (args is ["reset-demo", .. var resetOptions])
{
    if (!app.Environment.IsDevelopment() && !publicDemo)
    {
        Console.Error.WriteLine("reset-demo runs only in Development or with CIRCLESHIFT_PUBLIC_DEMO=true.");
        return 1;
    }

    if (!resetOptions.Contains("--yes"))
    {
        Console.Error.WriteLine("reset-demo deletes every row; pass --yes to confirm.");
        return 1;
    }

    await using var scope = app.Services.CreateAsyncScope();
    try
    {
        var result = await scope.ServiceProvider.GetRequiredService<DemoReset>()
            .ResetAsync(Environment.GetEnvironmentVariable("CIRCLESHIFT_DEMO_PASSWORD"));
        Console.WriteLine(
            $"Tables emptied: {result.TablesEmptied}; skills: {result.Seeded.SkillsAdded}; demo members: {result.Seeded.MembersAdded}; " +
            $"roles: {result.Seeded.RolesAdded}; accounts: {result.Seeded.AccountsAdded}; weekly availabilities: {result.Seeded.AvailabilityAdded}");
        return 0;
    }
    catch (DomainException error)
    {
        Console.Error.WriteLine($"{error.Code}: {error.Message}");
        return 1;
    }
}

// `dotnet run -- bootstrap-admin <email>` makes a registered member the first
// admin. It refuses once a verified admin exists; after that, admins grant roles.
if (args is ["bootstrap-admin", var adminEmail])
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CircleShiftDbContext>();
    try
    {
        var email = MemberAccount.NormalizeEmail(adminEmail);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Email == email);
        if (account is null)
        {
            Console.Error.WriteLine("No account with that email. Register first.");
            return 1;
        }

        var grant = await scope.ServiceProvider.GetRequiredService<RoleGrantService>().BootstrapFirstAdminAsync(account.MemberId);
        Console.WriteLine($"Member {grant.MemberId} is now an admin (grant {grant.Id}).");
        return 0;
    }
    catch (DomainException error)
    {
        Console.Error.WriteLine(error.Message);
        return 1;
    }
}

// `dotnet run -- settle-sessions` posts the credit journal of every completed
// session that is missing one (a recovery job; settlement normally happens in
// the confirming request). Safe to run any number of times.
if (args is ["settle-sessions"])
{
    await using var scope = app.Services.CreateAsyncScope();
    var posted = await scope.ServiceProvider.GetRequiredService<SettlementService>().SettleOutstandingAsync();
    Console.WriteLine($"Sessions settled: {posted}");
    return 0;
}

// `dotnet run -- reembed` queues every published post without a vector of
// its current text under the configured embedding model (after switching
// models, or after jobs failed for good), then works the queue until it is
// empty or the model stops answering. Safe to run any number of times.
if (args is ["reembed"])
{
    await using var scope = app.Services.CreateAsyncScope();
    var refresher = scope.ServiceProvider.GetRequiredService<EmbeddingRefresher>();
    var queued = await refresher.EnqueueMissingAsync();
    var result = await refresher.DrainAsync();
    Console.WriteLine(
        $"Model: {scope.ServiceProvider.GetRequiredService<CircleShift.Application.Abstractions.IEmbeddingProvider>().ModelVersion}; " +
        $"jobs queued: {queued}; embedded: {result.Embedded}; reused: {result.Reused}; skipped: {result.Skipped}; " +
        $"vectors removed: {result.Removed}; to retry: {result.Retried}; failed: {result.Failed}" +
        (result.Error is null ? string.Empty : $"; last error: {result.Error}"));
    return result.Retried + result.Failed > 0 ? 2 : 0;
}

// `dotnet run -- relay-messages` delivers real-time notices still pending in
// the message outbox (the API's background relay normally does this). Safe to
// run any number of times; clients dedupe repeated notices by message id.
if (args is ["relay-messages"])
{
    await using var scope = app.Services.CreateAsyncScope();
    var result = await scope.ServiceProvider.GetRequiredService<MessageOutboxRelay>().DrainAsync();
    Console.WriteLine($"Notices claimed: {result.Claimed}; delivered: {result.Delivered}; to retry: {result.Retried}; given up: {result.Abandoned}");
    return result.Retried + result.Abandoned > 0 ? 2 : 0;
}

if (trustedProxyHops > 0)
{
    app.UseForwardedHeaders();
}

app.UseCircleShiftSecurityHeaders();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapHub<ConversationHub>(ConversationHub.Path);

await app.RunAsync();
return 0;

public partial class Program;
