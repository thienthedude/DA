namespace CareFlow.Infrastructure.Assistant;

public sealed class GeminiOptions
{
    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = "gemini-2.5-flash";
    public string BaseUrl { get; init; } = "https://generativelanguage.googleapis.com";
    public int TimeoutSeconds { get; init; } = 12;
    public int MaxRequestsPerMinutePerClient { get; init; } = 15;

    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);
}
