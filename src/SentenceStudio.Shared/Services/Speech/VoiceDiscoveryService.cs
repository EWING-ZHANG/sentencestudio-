using Microsoft.Extensions.Logging;

namespace SentenceStudio.Services.Speech;

/// <summary>
/// Discovers available voices from the static Edge TTS catalog.
/// </summary>
public class VoiceDiscoveryService(ILogger<VoiceDiscoveryService> logger) : IVoiceDiscoveryService
{
    private readonly ILogger<VoiceDiscoveryService> _logger = logger;
    private readonly Dictionary<string, List<VoiceInfo>> _voiceCache = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> SupportedLanguages => EdgeTtsVoiceCatalog.SupportedLanguages;

    public string? GetLanguageCode(string language) => EdgeTtsVoiceCatalog.GetLanguageCode(language);

    public Task<List<VoiceInfo>> GetVoicesForLanguageAsync(string language, bool forceRefresh = false)
    {
        if (!forceRefresh && _voiceCache.TryGetValue(language, out var cached))
        {
            return Task.FromResult(cached);
        }

        var voices = EdgeTtsVoiceCatalog.GetVoicesForLanguage(language);
        if (voices.Count == 0)
        {
            var fallback = new List<VoiceInfo>
            {
                new()
                {
                    VoiceId = EdgeTtsVoiceCatalog.GetDefaultVoiceId(language),
                    Name = "Default",
                    Language = GetLanguageCode(language) ?? language,
                    Description = "Fallback Edge TTS voice"
                }
            };

            _voiceCache[language] = fallback;
            _logger.LogWarning("No catalog voices found for {Language}; using default fallback voice.", language);
            return Task.FromResult(fallback);
        }

        _voiceCache[language] = voices;
        _logger.LogInformation("Loaded {Count} Edge TTS voices for {Language}", voices.Count, language);
        return Task.FromResult(voices);
    }

    public void ClearCache()
    {
        _voiceCache.Clear();
        _logger.LogInformation("Voice cache cleared");
    }
}
