using CircleShift.Application.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Embeddings;

public static class EmbeddingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the embedding provider chosen in the <c>Embeddings</c> section
    /// (the mock when nothing is configured), the outbox worker and its CLI
    /// entry points. Bad settings stop the API at startup.
    /// </summary>
    public static IServiceCollection AddCircleShiftEmbeddings(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(EmbeddingOptions.Section).Get<EmbeddingOptions>() ?? new EmbeddingOptions();
        options.Validate();
        services.AddSingleton(options);

        if (options.Provider == EmbeddingOptions.HttpProvider)
        {
            services.AddHttpClient(HttpEmbeddingProvider.ClientName, client =>
            {
                var baseUrl = options.BaseUrl!.EndsWith('/') ? options.BaseUrl : options.BaseUrl + "/";
                client.BaseAddress = new Uri(baseUrl);
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            });
            services.AddSingleton(provider => new EmbeddingQuota(options.DailyTextLimit, provider.GetRequiredService<IClock>()));
            services.AddSingleton<IEmbeddingProvider>(provider => new QuotaEmbeddingProvider(
                new HttpEmbeddingProvider(
                    provider.GetRequiredService<IHttpClientFactory>(),
                    options,
                    provider.GetRequiredService<ILogger<HttpEmbeddingProvider>>()),
                provider.GetRequiredService<EmbeddingQuota>()));
        }
        else
        {
            services.AddSingleton<IEmbeddingProvider>(new MockEmbeddingProvider(options.Dimensions));
        }

        services.AddScoped<EmbeddingRefresher>();
        if (options.WorkerIntervalSeconds > 0)
        {
            services.AddHostedService<EmbeddingWorker>();
        }

        return services;
    }
}
