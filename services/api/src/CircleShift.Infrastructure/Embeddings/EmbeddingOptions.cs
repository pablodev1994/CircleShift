namespace CircleShift.Infrastructure.Embeddings;

/// <summary>
/// The <c>Embeddings</c> configuration section. With no settings at all the
/// deterministic mock provider is used, so the API, CI and the demo work
/// offline; set <see cref="Provider"/> to <c>http</c> to use a local or hosted
/// model behind an OpenAI-compatible <c>/embeddings</c> endpoint.
/// </summary>
public sealed class EmbeddingOptions
{
    public const string Section = "Embeddings";

    public const string MockProvider = "mock";
    public const string HttpProvider = "http";

    /// <summary><c>mock</c> (default) or <c>http</c>.</summary>
    public string Provider { get; set; } = MockProvider;

    /// <summary>For <c>http</c>: the API base URL, e.g. <c>http://127.0.0.1:11434/v1/</c> or <c>https://api.openai.com/v1/</c>.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>For <c>http</c>: the model name sent with each request.</summary>
    public string? Model { get; set; }

    /// <summary>For <c>http</c>: sent as a bearer token when set. Read from the environment or a secret store, never committed.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Vector length. The mock defaults to 256; for <c>http</c> it must match what the model returns.</summary>
    public int Dimensions { get; set; } = 256;

    /// <summary>For <c>http</c>: also send <c>dimensions</c> in the request (models that can shorten their vectors).</summary>
    public bool RequestDimensions { get; set; }

    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>For <c>http</c>: texts the API may send to the model per UTC day (per process); 0 means no limit.</summary>
    public int DailyTextLimit { get; set; } = 2000;

    /// <summary>Jobs (and texts) per worker round and per model request.</summary>
    public int BatchSize { get; set; } = 16;

    /// <summary>Seconds between worker rounds; 0 turns the background worker off (tests, one-off CLI runs).</summary>
    public int WorkerIntervalSeconds { get; set; } = 10;

    /// <summary>How long a claimed job is hidden from other workers.</summary>
    public int LeaseSeconds { get; set; } = 300;

    /// <summary>Attempts before a job is marked failed (ranking then keeps using keywords for that post).</summary>
    public int MaxAttempts { get; set; } = 5;

    public void Validate()
    {
        var problems = new List<string>();
        if (Provider is not (MockProvider or HttpProvider))
        {
            problems.Add($"Provider must be '{MockProvider}' or '{HttpProvider}'.");
        }

        if (Provider == HttpProvider)
        {
            if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                problems.Add("BaseUrl must be an absolute http(s) URL for the http provider.");
            }

            if (string.IsNullOrWhiteSpace(Model))
            {
                problems.Add("Model is required for the http provider.");
            }
        }

        if (Dimensions is < 8 or > Domain.Matching.PostEmbedding.MaxDimensions)
        {
            problems.Add($"Dimensions must be 8-{Domain.Matching.PostEmbedding.MaxDimensions}.");
        }

        if (TimeoutSeconds is < 1 or > 120)
        {
            problems.Add("TimeoutSeconds must be 1-120.");
        }

        if (DailyTextLimit < 0 || BatchSize is < 1 or > 256 || WorkerIntervalSeconds < 0 || LeaseSeconds < 10 || MaxAttempts < 1)
        {
            problems.Add("DailyTextLimit ≥ 0, BatchSize 1-256, WorkerIntervalSeconds ≥ 0, LeaseSeconds ≥ 10 and MaxAttempts ≥ 1.");
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException($"{Section} configuration: {string.Join(" ", problems)}");
        }
    }
}
