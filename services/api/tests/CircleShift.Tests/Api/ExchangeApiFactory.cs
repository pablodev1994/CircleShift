using CircleShift.Application.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CircleShift.Tests.Api;

/// <summary>
/// The in-memory API with a domain clock that tests can move forward, so
/// invitation expiry can be checked without waiting a week. Sign-in cookies
/// keep using real time.
/// </summary>
public sealed class ExchangeApiFactory : AccountsApiFactory
{
    public ShiftableClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);
        });
    }
}

public sealed class ShiftableClock : IClock
{
    private long offsetTicks;

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref offsetTicks));

    public void Advance(TimeSpan by) => Interlocked.Add(ref offsetTicks, by.Ticks);
}
