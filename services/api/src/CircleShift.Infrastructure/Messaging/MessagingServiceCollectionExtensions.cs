using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CircleShift.Infrastructure.Messaging;

public static class MessagingServiceCollectionExtensions
{
    /// <summary>Registers the <c>Messaging</c> settings, the outbox relay and (unless turned off) its background worker.</summary>
    public static IServiceCollection AddCircleShiftMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(MessagingOptions.Section).Get<MessagingOptions>() ?? new MessagingOptions();
        options.Validate();
        services.Replace(ServiceDescriptor.Singleton(options));
        services.TryAddScoped<MessageOutboxRelay>();
        if (options.OutboxIntervalSeconds > 0)
        {
            services.AddHostedService<MessageOutboxWorker>();
        }

        return services;
    }
}
