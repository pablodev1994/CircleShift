using CircleShift.Api.Deployment;
using Microsoft.Extensions.Configuration;

namespace CircleShift.Tests.Deployment;

public sealed class PublicDemoChecksTests
{
    private const string StrongPassword = "public-demo-password-1";

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)))
            .Build();

    private static IConfiguration SafeConfig() => Config(("Deployment:TrustedProxyHops", "2"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("false")]
    [InlineData("1")]
    [InlineData("yes")]
    public void Nothing_is_checked_when_the_public_demo_is_off(string? flag)
    {
        Assert.Empty(PublicDemoChecks.Problems(Config(("Auth:SecureCookies", "false")), isDevelopment: false, flag, demoPassword: null));
    }

    [Fact]
    public void Development_is_never_checked()
    {
        Assert.Empty(PublicDemoChecks.Problems(Config(("Auth:SecureCookies", "false")), isDevelopment: true, "true", demoPassword: null));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData(" True ")]
    public void A_correct_configuration_passes(string flag)
    {
        Assert.Empty(PublicDemoChecks.Problems(SafeConfig(), isDevelopment: false, flag, StrongPassword));
    }

    [Fact]
    public void Every_unsafe_setting_is_reported_in_a_fixed_order()
    {
        var config = Config(("Auth:SecureCookies", "false"), ("Embeddings:Provider", "http"));

        var problems = PublicDemoChecks.Problems(config, isDevelopment: false, "true", "short");

        Assert.Equal(
            [
                PublicDemoChecks.InsecureCookies,
                PublicDemoChecks.ForwardedHeadersOff,
                PublicDemoChecks.WeakDemoPassword,
                PublicDemoChecks.EmbeddingsNotMock,
            ],
            problems);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("fifteen-chars-x")]
    public void Demo_password_needs_sixteen_characters(string? password)
    {
        Assert.Equal([PublicDemoChecks.WeakDemoPassword], PublicDemoChecks.Problems(SafeConfig(), isDevelopment: false, "true", password));
        Assert.Empty(PublicDemoChecks.Problems(SafeConfig(), isDevelopment: false, "true", "sixteen-chars-xx"));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("1", false)]
    [InlineData("3", false)]
    public void The_api_must_trust_at_least_one_proxy_hop(string hops, bool refused)
    {
        var problems = PublicDemoChecks.Problems(Config(("Deployment:TrustedProxyHops", hops)), isDevelopment: false, "true", StrongPassword);

        Assert.Equal(refused, problems.Contains(PublicDemoChecks.ForwardedHeadersOff));
    }

    [Fact]
    public void Problems_never_contain_configured_values()
    {
        var secret = "http-embedding-secret-value";
        var config = Config(("Embeddings:Provider", secret), ("Auth:SecureCookies", "false"));

        var problems = PublicDemoChecks.Problems(config, isDevelopment: false, "true", "leaky-pass");

        Assert.All(problems, problem =>
        {
            Assert.DoesNotContain(secret, problem, StringComparison.Ordinal);
            Assert.DoesNotContain("leaky", problem, StringComparison.Ordinal);
        });
    }
}
