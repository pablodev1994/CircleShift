using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CircleShift.Tests.Api;

/// <summary>
/// Staging runs the API over plain HTTP behind a TLS-terminating proxy, with
/// Secure cookies on. The forwarded scheme is trusted only when
/// <c>Deployment:TrustedProxyHops</c> says so.
/// </summary>
public sealed class ForwardedHeadersTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient ClientWith(int? hops)
    {
        var configured = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Auth:SecureCookies", "true");
            if (hops is not null)
            {
                builder.UseSetting("Deployment:TrustedProxyHops", hops.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        });
        return configured.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost"), HandleCookies = false });
    }

    private static HttpRequestMessage CsrfRequest(string? forwardedProto)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/csrf");
        if (forwardedProto is not null)
        {
            request.Headers.Add("X-Forwarded-Proto", forwardedProto);
            request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        }

        return request;
    }

    [Fact]
    public async Task Trusted_proxy_hop_turns_forwarded_https_into_secure_cookies()
    {
        using var client = ClientWith(1);

        var response = await client.SendAsync(CsrfRequest("https"));

        Assert.True(response.IsSuccessStatusCode, $"Expected success, got {(int)response.StatusCode}.");
        var cookies = response.Headers.GetValues("Set-Cookie").ToList();
        Assert.NotEmpty(cookies);
        Assert.All(cookies, cookie => Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Forwarded_headers_are_ignored_unless_hops_are_configured()
    {
        using var client = ClientWith(null);

        var response = await client.SendAsync(CsrfRequest("https"));

        // Secure-only antiforgery refuses a request it sees as plain HTTP.
        Assert.False(response.IsSuccessStatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Plain_http_through_a_trusted_proxy_still_gets_no_cookies()
    {
        using var client = ClientWith(1);

        var response = await client.SendAsync(CsrfRequest("http"));

        Assert.False(response.IsSuccessStatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public void Out_of_range_hop_counts_stop_start_up(int hops)
    {
        var error = Assert.ThrowsAny<Exception>(() => ClientWith(hops).Dispose());
        Assert.Contains("Deployment:TrustedProxyHops", error.ToString(), StringComparison.Ordinal);
    }
}
