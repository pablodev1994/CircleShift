using System.Collections.Concurrent;
using System.Net;
using CircleShift.Api.Realtime;
using CircleShift.Application.Abstractions;
using CircleShift.Domain.Messaging;
using CircleShift.Infrastructure.Messaging;
using CircleShift.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CircleShift.Tests.Api;

/// <summary>
/// The in-memory API with a notifier that records, for every notice, whether
/// the message was already in the database (persist before notify), and can
/// be told to fail. Sessions keep their cookies in a jar the hub client shares.
/// </summary>
public sealed class MessagingApiFactory : AccountsApiFactory
{
    public RecordingNotifier Notifier { get; private set; } = null!;

    public (ApiSession Session, CookieContainer Jar) NewJarSession()
    {
        var jar = new CookieContainer();
        return (new ApiSession(CreateDefaultClient(new Uri("https://localhost"), new CookieJarHandler(jar))), jar);
    }

    /// <summary>A hub connection over long polling through the test server, sending the jar's cookies.</summary>
    public HubConnection NewHubConnection(CookieContainer jar) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri($"https://localhost{ConversationHub.Path}"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => new CookieJarHandler(jar) { InnerHandler = Server.CreateHandler() };
            })
            .Build();

    /// <summary>One outbox relay round, as the background worker would run it.</summary>
    public Task<OutboxRunResult> RelayAsync() =>
        WithServiceAsync<OutboxRunResult, MessageOutboxRelay>(relay => relay.RunOnceAsync());

    public Task<MessageOutboxEntry?> OutboxEntryAsync(Guid messageId) =>
        WithServiceAsync<MessageOutboxEntry?, CircleShiftDbContext>(db =>
            db.MessageOutbox.AsNoTracking().SingleOrDefaultAsync(entry => entry.MessageId == messageId));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        // No head start for the request's own delivery: tests run relay rounds right after sending.
        builder.UseSetting("Messaging:RelayAfterSeconds", "0");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IMessageNotifier>();
            services.AddSingleton<SignalRMessageNotifier>();
            services.AddSingleton<IMessageNotifier>(provider =>
                Notifier = new RecordingNotifier(provider, provider.GetRequiredService<SignalRMessageNotifier>()));
        });
    }
}

public sealed class RecordingNotifier(IServiceProvider services, IMessageNotifier inner) : IMessageNotifier
{
    public ConcurrentQueue<(StoredMessageNotice Notice, bool AlreadyStored)> Notices { get; } = new();

    public volatile bool Fail;

    public async Task MessageStoredAsync(StoredMessageNotice notice, CancellationToken cancellationToken = default)
    {
        await using (var scope = services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<CircleShiftDbContext>().Messages
                .AnyAsync(message => message.Id == notice.MessageId, cancellationToken);
            Notices.Enqueue((notice, stored));
        }

        if (Fail)
        {
            throw new HttpRequestException("Transport down (test).");
        }

        await inner.MessageStoredAsync(notice, cancellationToken);
    }

    public IReadOnlyList<(StoredMessageNotice Notice, bool AlreadyStored)> For(Guid conversationId) =>
        [.. Notices.Where(entry => entry.Notice.ConversationId == conversationId)];
}

/// <summary>Keeps cookies in a container the test owns (the factory's own client hides its jar).</summary>
public sealed class CookieJarHandler(CookieContainer jar) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var header = jar.GetCookieHeader(uri);
        if (!string.IsNullOrEmpty(header))
        {
            request.Headers.Remove("Cookie");
            request.Headers.Add("Cookie", header);
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var cookie in cookies)
            {
                jar.SetCookies(uri, cookie);
            }
        }

        return response;
    }
}
