using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CircleShift.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Embeddings;

/// <summary>
/// A local or hosted model behind an OpenAI-compatible <c>POST /embeddings</c>
/// endpoint (OpenAI, Azure OpenAI with a compatible gateway, Ollama,
/// llama.cpp server, vLLM…). Every failure becomes an
/// <see cref="EmbeddingUnavailableException"/> with a short code; request and
/// response bodies are never logged.
/// </summary>
public sealed class HttpEmbeddingProvider(IHttpClientFactory httpClients, EmbeddingOptions options, ILogger<HttpEmbeddingProvider> logger)
    : IEmbeddingProvider
{
    public const string ClientName = "embeddings";

    public string ModelVersion { get; } = $"http:{options.Model}@{options.Dimensions}";

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
        {
            return [];
        }

        var client = httpClients.CreateClient(ClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, "embeddings")
        {
            Content = JsonContent.Create(new EmbeddingRequest(
                options.Model!,
                texts,
                options.RequestDimensions ? options.Dimensions : null)),
        };
        if (!string.IsNullOrEmpty(options.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (TaskCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EmbeddingUnavailableException(EmbeddingErrorCodes.Timeout, "The embedding model did not answer in time.", error);
        }
        catch (HttpRequestException error)
        {
            throw new EmbeddingUnavailableException(EmbeddingErrorCodes.Unreachable, "The embedding model could not be reached.", error);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Embedding model answered HTTP {StatusCode}", (int)response.StatusCode);
                throw new EmbeddingUnavailableException(
                    response.StatusCode == HttpStatusCode.TooManyRequests ? EmbeddingErrorCodes.QuotaExceeded : EmbeddingErrorCodes.HttpError,
                    $"The embedding model answered HTTP {(int)response.StatusCode}.");
            }

            EmbeddingResponse? body;
            try
            {
                body = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(cancellationToken);
            }
            catch (JsonException error)
            {
                throw new EmbeddingUnavailableException(EmbeddingErrorCodes.InvalidOutput, "The embedding model's answer is not valid JSON.", error);
            }
            catch (TaskCanceledException error) when (!cancellationToken.IsCancellationRequested)
            {
                throw new EmbeddingUnavailableException(EmbeddingErrorCodes.Timeout, "The embedding model did not answer in time.", error);
            }

            return Validate(body, texts.Count);
        }
    }

    /// <summary>One finite vector of the configured length per input, matched by <c>index</c>.</summary>
    private float[][] Validate(EmbeddingResponse? body, int expected)
    {
        var data = body?.Data;
        if (data is null || data.Count != expected)
        {
            throw Invalid("The embedding model returned a different number of vectors than texts sent.");
        }

        var vectors = new float[expected][];
        foreach (var item in data)
        {
            if (item.Index is not { } index || index < 0 || index >= expected || vectors[index] is not null)
            {
                throw Invalid("The embedding model returned missing or repeated indexes.");
            }

            if (item.Embedding is null || item.Embedding.Length != options.Dimensions || item.Embedding.Any(value => !float.IsFinite(value)))
            {
                throw Invalid($"The embedding model returned a vector that is not {options.Dimensions} finite numbers.");
            }

            vectors[index] = item.Embedding;
        }

        return vectors;
    }

    private static EmbeddingUnavailableException Invalid(string message) => new(EmbeddingErrorCodes.InvalidOutput, message);

    private sealed record EmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input,
        [property: JsonPropertyName("dimensions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Dimensions);

    private sealed record EmbeddingResponse([property: JsonPropertyName("data")] List<EmbeddingItem>? Data);

    private sealed record EmbeddingItem(
        [property: JsonPropertyName("index")] int? Index,
        [property: JsonPropertyName("embedding")] float[]? Embedding);
}
