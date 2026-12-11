using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Messaging;

/// <summary>Runs <see cref="MessageOutboxRelay"/> every <see cref="MessagingOptions.OutboxIntervalSeconds"/> inside the API process.</summary>
public sealed class MessageOutboxWorker(IServiceScopeFactory scopes, MessagingOptions options, ILogger<MessageOutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.OutboxIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<MessageOutboxRelay>().DrainAsync(maxRounds: 10, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                // The database may be briefly away; the next tick tries again.
                logger.LogError(error, "Message outbox round failed");
            }
        }
    }
}
