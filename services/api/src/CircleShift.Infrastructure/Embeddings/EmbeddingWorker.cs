using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Embeddings;

/// <summary>Runs <see cref="EmbeddingRefresher"/> every <see cref="EmbeddingOptions.WorkerIntervalSeconds"/> inside the API process.</summary>
public sealed class EmbeddingWorker(IServiceScopeFactory scopes, EmbeddingOptions options, ILogger<EmbeddingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.WorkerIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<EmbeddingRefresher>().DrainAsync(maxRounds: 10, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                // The database may be briefly away; the next tick tries again.
                logger.LogError(error, "Embedding worker round failed");
            }
        }
    }
}
