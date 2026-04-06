using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SentenceStudio.WebApp.Services;

public sealed class ConversationTranscriptionService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly ILogger<ConversationTranscriptionService> _logger;
    private readonly string? _apiKey;

    public ConversationTranscriptionService(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<ConversationTranscriptionService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
        _apiKey =
            configuration["ElevenLabsKey"] ??
            configuration["ElevenLabs:ApiKey"] ??
            configuration["Speech:ElevenLabsKey"];
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey);

    public async Task<ConversationTranscriptionResult> TranscribeAsync(
        Stream audioStream,
        string fileName,
        string? contentType,
        string? language,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("ElevenLabs speech-to-text is not configured.");
        }

        if (audioStream.CanSeek)
        {
            audioStream.Position = 0;
        }

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("scribe_v2"), "model_id");
        form.Add(new StringContent("false"), "tag_audio_events");
        form.Add(new StringContent("none"), "timestamps_granularity");

        var normalizedLanguage = NormalizeLanguageCode(language);
        if (!string.IsNullOrWhiteSpace(normalizedLanguage))
        {
            form.Add(new StringContent(normalizedLanguage), "language_code");
        }

        using var streamContent = new StreamContent(audioStream);
        if (!string.IsNullOrWhiteSpace(contentType))
        {
            streamContent.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }

        form.Add(streamContent, "file", string.IsNullOrWhiteSpace(fileName) ? "voice-turn.webm" : fileName);

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/speech-to-text")
        {
            Content = form
        };
        request.Headers.TryAddWithoutValidation("xi-api-key", _apiKey);

        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        var rawResponse = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "Conversation transcription failed with status {StatusCode}: {Body}",
                (int)response.StatusCode,
                rawResponse);

            throw new InvalidOperationException($"Conversation transcription failed with status {(int)response.StatusCode}.");
        }

        var payload = JsonSerializer.Deserialize<ElevenLabsTranscriptionResponse>(rawResponse, JsonOptions);
        if (string.IsNullOrWhiteSpace(payload?.Text))
        {
            throw new InvalidOperationException("Conversation transcription returned no text.");
        }

        return new ConversationTranscriptionResult(
            payload.Text.Trim(),
            string.IsNullOrWhiteSpace(payload.LanguageCode) ? normalizedLanguage : payload.LanguageCode);
    }

    private static string? NormalizeLanguageCode(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        var normalized = language.Trim().ToLowerInvariant();

        if (normalized.StartsWith("en") || normalized.Contains("english"))
        {
            return "en";
        }

        if (normalized.StartsWith("ko") || normalized.Contains("korean"))
        {
            return "ko";
        }

        if (normalized.StartsWith("es") || normalized.Contains("spanish"))
        {
            return "es";
        }

        if (normalized.StartsWith("de") || normalized.Contains("german"))
        {
            return "de";
        }

        if (normalized.StartsWith("fr") || normalized.Contains("french"))
        {
            return "fr";
        }

        return null;
    }

    private sealed class ElevenLabsTranscriptionResponse
    {
        [JsonPropertyName("text")]
        public string? Text { get; set; }

        [JsonPropertyName("language_code")]
        public string? LanguageCode { get; set; }
    }
}

public sealed record ConversationTranscriptionResult(string Text, string? LanguageCode);
