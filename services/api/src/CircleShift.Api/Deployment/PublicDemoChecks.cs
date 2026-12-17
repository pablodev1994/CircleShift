using CircleShift.Infrastructure.Embeddings;

namespace CircleShift.Api.Deployment;

/// <summary>
/// The public demo (<c>CIRCLESHIFT_PUBLIC_DEMO=true</c>) is reachable by anyone
/// on the internet and publishes its demo password. Outside Development it
/// refuses to run any command — serve, migrate, seed, reset-demo — unless the
/// settings below hold. Problems are reported as codes only, never values.
/// </summary>
public static class PublicDemoChecks
{
    public const string EnvironmentVariable = "CIRCLESHIFT_PUBLIC_DEMO";
    public const string DemoPasswordVariable = "CIRCLESHIFT_DEMO_PASSWORD";

    /// <summary>The demo password is published, so length is the only defence against guessing other demo installs' passwords.</summary>
    public const int MinimumDemoPasswordLength = 16;

    public const string InsecureCookies = "insecure_cookies";
    public const string ForwardedHeadersOff = "forwarded_headers_off";
    public const string WeakDemoPassword = "weak_demo_password";
    public const string EmbeddingsNotMock = "embeddings_not_mock";

    public static bool IsEnabled(string? value) =>
        string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Codes of the settings that make a public demo unsafe, in a fixed order.
    /// Empty when the demo is off, in Development, or configured correctly.
    /// </summary>
    public static IReadOnlyList<string> Problems(
        IConfiguration configuration,
        bool isDevelopment,
        string? publicDemo,
        string? demoPassword)
    {
        if (!IsEnabled(publicDemo) || isDevelopment)
        {
            return [];
        }

        var problems = new List<string>();

        // Browsers reach the demo over https only; cookies must never travel over http.
        if (!configuration.GetValue("Auth:SecureCookies", true))
        {
            problems.Add(InsecureCookies);
        }

        // The API sits behind the web proxy (and a TLS edge); without a trusted
        // hop it sees plain http and Secure antiforgery refuses every sign-in.
        if (configuration.GetValue("Deployment:TrustedProxyHops", 0) < 1)
        {
            problems.Add(ForwardedHeadersOff);
        }

        if (string.IsNullOrEmpty(demoPassword) || demoPassword.Length < MinimumDemoPasswordLength)
        {
            problems.Add(WeakDemoPassword);
        }

        // Visitors' posts must not be sent to an outside model service.
        var provider = configuration["Embeddings:Provider"] ?? EmbeddingOptions.MockProvider;
        if (!string.Equals(provider, EmbeddingOptions.MockProvider, StringComparison.Ordinal))
        {
            problems.Add(EmbeddingsNotMock);
        }

        return problems;
    }
}
