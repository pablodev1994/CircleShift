using CircleShift.Application.Abstractions;
using CircleShift.Domain.Accounts;
using CircleShift.Infrastructure.Accounts;
using CircleShift.Infrastructure.Circles;
using CircleShift.Infrastructure.Credits;
using CircleShift.Infrastructure.Exchanges;
using CircleShift.Infrastructure.Matching;
using CircleShift.Infrastructure.Messaging;
using CircleShift.Infrastructure.Metrics;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Posts;
using CircleShift.Infrastructure.Profiles;
using CircleShift.Infrastructure.Seeding;
using CircleShift.Infrastructure.Sessions;
using CircleShift.Infrastructure.Skills;
using CircleShift.Infrastructure.Time;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CircleShift.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCircleShiftInfrastructure(this IServiceCollection services, string postgresConnectionString)
    {
        services.AddDbContext<CircleShiftDbContext>(options =>
            options.UseNpgsql(postgresConnectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__ef_migrations_history")));

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IPasswordHasher<MemberAccount>, PasswordHasher<MemberAccount>>();
        services.AddScoped<AccountService>();
        services.AddScoped<MemberAccessService>();
        services.AddScoped<RoleGrantService>();
        services.AddScoped<ProfileService>();
        services.AddScoped<PostService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<ExchangeService>();
        services.AddScoped<MatchService>();
        services.AddScoped<ConversationService>();
        services.TryAddSingleton(new MessagingOptions());
        services.TryAddScoped<MessageOutboxRelay>();
        services.TryAddSingleton<IMessageNotifier, NoMessageNotifier>();
        services.AddScoped<SessionService>();
        services.AddScoped<SettlementService>();
        services.AddScoped<WalletService>();
        services.AddScoped<SkillCatalogService>();
        services.AddScoped<CircleService>();
        services.AddScoped<CommunityMetricsService>();
        services.AddScoped<DemoDataSeeder>();
        services.AddScoped<DemoReset>();
        return services;
    }
}
