using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using Microsoft.Extensions.Logging;

namespace CareFlow.Infrastructure.Assistant;

public sealed class GeminiRestClient(
    HttpClient httpClient,
    GeminiOptions options,
    ILogger<GeminiRestClient> logger) : IGeminiTextClient
{
    private const int MaxHistoryTurns = 6;
    private const int MaxTurnCharacters = 400;

    public bool IsConfigured => options.HasApiKey;

    public async Task<GeminiGenerateResponse> GenerateTextAsync(
        GeminiGenerateRequest request,
        CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new GeminiGenerateResponse(false, null, "NotConfigured");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.UserPrompt))
        {
            return new GeminiGenerateResponse(false, null, "EmptyPrompt");
        }

        var baseUrl = string.IsNullOrWhiteSpace(options.BaseUrl)
            ? "https://generativelanguage.googleapis.com"
            : options.BaseUrl.Trim().TrimEnd('/');
        var model = string.IsNullOrWhiteSpace(options.Model)
            ? "gemini-2.5-flash"
            : options.Model.Trim();

        var endpoint = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(model)}:generateContent";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var requestUri))
        {
            logger.LogWarning("Gemini generateContent skipped due to invalid endpoint configuration.");
            return new GeminiGenerateResponse(false, null, "InvalidEndpoint");
        }

        var payload = BuildPayload(request);
        var jsonBody = JsonSerializer.Serialize(payload);
        var timeoutSeconds = Math.Clamp(options.TimeoutSeconds, 3, 30);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.TryAddWithoutValidation("x-goog-api-key", options.ApiKey.Trim());

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            using var response = await httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Gemini generateContent returned HTTP {StatusCode}.", (int)response.StatusCode);
                return new GeminiGenerateResponse(false, null, $"Http{(int)response.StatusCode}");
            }

            var responseBody = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            var text = ExtractResponseText(responseBody);
            if (string.IsNullOrWhiteSpace(text))
            {
                logger.LogWarning("Gemini generateContent returned an empty candidate text.");
                return new GeminiGenerateResponse(false, null, "EmptyResponse");
            }

            return new GeminiGenerateResponse(true, text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Gemini generateContent timed out after {TimeoutSeconds}s.", timeoutSeconds);
            return new GeminiGenerateResponse(false, null, "Timeout");
        }
        catch (OperationCanceledException)
        {
            return new GeminiGenerateResponse(false, null, "Cancelled");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Gemini generateContent network error (StatusCode: {StatusCode}).", ex.StatusCode);
            return new GeminiGenerateResponse(false, null, "NetworkError");
        }
        catch (JsonException)
        {
            logger.LogWarning("Gemini generateContent returned malformed JSON.");
            return new GeminiGenerateResponse(false, null, "InvalidJson");
        }
        catch (Exception ex)
        {
            logger.LogWarning("Gemini generateContent failed unexpectedly ({ExceptionType}).", ex.GetType().Name);
            return new GeminiGenerateResponse(false, null, "UnexpectedError");
        }
    }

    private static GeminiGenerateContentPayload BuildPayload(GeminiGenerateRequest request)
    {
        var contents = new List<GeminiContentPayload>(MaxHistoryTurns + 1);

        if (request.History is { Count: > 0 })
        {
            var validTurns = new List<(string Role, string Text)>(request.History.Count);
            foreach (var turn in request.History)
            {
                if (turn is null || string.IsNullOrWhiteSpace(turn.Content))
                    continue;

                var role = NormalizeRole(turn.Role);
                if (role is null)
                    continue;

                var text = turn.Content.Trim();
                if (text.Length > MaxTurnCharacters)
                {
                    text = text[..MaxTurnCharacters];
                }

                validTurns.Add((role, text));
            }

            var startIdx = Math.Max(0, validTurns.Count - MaxHistoryTurns);
            for (int i = startIdx; i < validTurns.Count; i++)
            {
                contents.Add(new GeminiContentPayload(
                    validTurns[i].Role,
                    [new GeminiPartPayload(validTurns[i].Text)]));
            }
        }

        contents.Add(new GeminiContentPayload(
            "user",
            [new GeminiPartPayload(request.UserPrompt.Trim())]));

        return new GeminiGenerateContentPayload(
            SystemInstruction: new GeminiSystemInstructionPayload([new GeminiPartPayload(request.SystemInstruction ?? string.Empty)]),
            Contents: contents,
            GenerationConfig: new GeminiGenerationConfigPayload(Temperature: 0.3, MaxOutputTokens: 450));
    }

    private static string? NormalizeRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return null;
        var trimmed = role.Trim();
        if (string.Equals(trimmed, "user", StringComparison.OrdinalIgnoreCase))
            return "user";
        if (string.Equals(trimmed, "model", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "assistant", StringComparison.OrdinalIgnoreCase))
            return "model";
        return null;
    }

    private static string? ExtractResponseText(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody)) return null;

        using var document = JsonDocument.Parse(responseBody);
        if (!document.RootElement.TryGetProperty("candidates", out var candidates)
            || candidates.ValueKind != JsonValueKind.Array
            || candidates.GetArrayLength() == 0)
        {
            return null;
        }

        var firstCandidate = candidates[0];
        if (!firstCandidate.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.Object
            || !content.TryGetProperty("parts", out var parts)
            || parts.ValueKind != JsonValueKind.Array
            || parts.GetArrayLength() == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object) continue;

            if (part.TryGetProperty("thought", out var thoughtProp)
                && thoughtProp.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (part.TryGetProperty("text", out var textProp)
                && textProp.ValueKind == JsonValueKind.String)
            {
                var segment = textProp.GetString();
                if (!string.IsNullOrWhiteSpace(segment))
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(segment.Trim());
                }
            }
        }

        var text = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private sealed record GeminiPartPayload([property: JsonPropertyName("text")] string Text);

    private sealed record GeminiSystemInstructionPayload(
        [property: JsonPropertyName("parts")] IReadOnlyList<GeminiPartPayload> Parts);

    private sealed record GeminiContentPayload(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("parts")] IReadOnlyList<GeminiPartPayload> Parts);

    private sealed record GeminiGenerationConfigPayload(
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("maxOutputTokens")] int MaxOutputTokens);

    private sealed record GeminiGenerateContentPayload(
        [property: JsonPropertyName("system_instruction")] GeminiSystemInstructionPayload SystemInstruction,
        [property: JsonPropertyName("contents")] IReadOnlyList<GeminiContentPayload> Contents,
        [property: JsonPropertyName("generationConfig")] GeminiGenerationConfigPayload GenerationConfig);
}
