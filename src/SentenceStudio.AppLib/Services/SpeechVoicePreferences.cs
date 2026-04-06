using Microsoft.Extensions.Logging;
using SentenceStudio.Abstractions;
using SentenceStudio.Services.Speech;

namespace SentenceStudio.Services;

/// <summary>
/// Manages speech voice preferences for learning activities.
/// Supports per-language voice selection with fallback to global default.
/// </summary>
public class SpeechVoicePreferences
{
    private readonly ILogger<SpeechVoicePreferences> _logger;
    private readonly IPreferencesService _preferences;

    private const string KEY_GLOBAL_VOICE_ID = "global_speech_voice_id";
    private const string KEY_VOICE_PREFIX = "speech_voice_";
    private const string LEGACY_KEY_QUIZ_VOICE_ID = "vocab_quiz_voice_id";
    private const string DEFAULT_VOICE_ID = EdgeTtsVoiceCatalog.DefaultGlobalVoiceId;

    private static readonly Dictionary<string, string> DefaultVoicesByLanguage =
        EdgeTtsVoiceCatalog.DefaultVoiceIdsByLanguage.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.OrdinalIgnoreCase);

    public SpeechVoicePreferences(ILogger<SpeechVoicePreferences> logger, IPreferencesService preferences)
    {
        _logger = logger;
        _preferences = preferences;

        MigrateFromLegacyQuizVoiceIfNeeded();
        NormalizeStoredVoicePreferences();
    }

    public string VoiceId
    {
        get => EdgeTtsVoiceCatalog.NormalizeVoiceId(_preferences.Get(KEY_GLOBAL_VOICE_ID, DEFAULT_VOICE_ID));
        set
        {
            var normalized = EdgeTtsVoiceCatalog.NormalizeVoiceId(value);
            _preferences.Set(KEY_GLOBAL_VOICE_ID, normalized);
            _logger.LogInformation("Global speech voice ID set to: {VoiceId}", normalized);
        }
    }

    public string GetVoiceForLanguage(string language)
    {
        if (string.IsNullOrEmpty(language))
        {
            return VoiceId;
        }

        var key = KEY_VOICE_PREFIX + language;
        var voiceId = _preferences.Get(key, string.Empty);
        if (!string.IsNullOrEmpty(voiceId))
        {
            return EdgeTtsVoiceCatalog.NormalizeVoiceId(voiceId, language);
        }

        if (DefaultVoicesByLanguage.TryGetValue(language, out var defaultVoice))
        {
            return EdgeTtsVoiceCatalog.NormalizeVoiceId(defaultVoice, language);
        }

        return EdgeTtsVoiceCatalog.NormalizeVoiceId(VoiceId, language);
    }

    public void SetVoiceForLanguage(string language, string voiceId)
    {
        if (string.IsNullOrEmpty(language))
        {
            _logger.LogWarning("Cannot set voice for empty language");
            return;
        }

        var key = KEY_VOICE_PREFIX + language;
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            _preferences.Remove(key);
            _logger.LogInformation("Cleared voice preference for {Language}", language);
            return;
        }

        var normalized = EdgeTtsVoiceCatalog.NormalizeVoiceId(voiceId, language);
        _preferences.Set(key, normalized);
        _logger.LogInformation("Voice for {Language} set to: {VoiceId}", language, normalized);
    }

    public static string GetPreferenceKey(string language) => KEY_VOICE_PREFIX + language;

    private void MigrateFromLegacyQuizVoiceIfNeeded()
    {
        const string migrationKey = "global_voice_migration_complete";
        const string migrationV2Key = "per_language_voice_migration_complete";

        if (!_preferences.Get(migrationKey, false))
        {
            var legacyVoiceId = _preferences.Get(LEGACY_KEY_QUIZ_VOICE_ID, string.Empty);
            var globalVoiceId = _preferences.Get(KEY_GLOBAL_VOICE_ID, string.Empty);

            if (string.IsNullOrWhiteSpace(globalVoiceId) && !string.IsNullOrWhiteSpace(legacyVoiceId))
            {
                _preferences.Set(KEY_GLOBAL_VOICE_ID, EdgeTtsVoiceCatalog.NormalizeVoiceId(legacyVoiceId));
            }

            _preferences.Set(migrationKey, true);
        }

        if (!_preferences.Get(migrationV2Key, false))
        {
            var globalVoiceId = _preferences.Get(KEY_GLOBAL_VOICE_ID, string.Empty);
            var koreanKey = KEY_VOICE_PREFIX + "Korean";
            var koreanVoiceId = _preferences.Get(koreanKey, string.Empty);

            if (!string.IsNullOrWhiteSpace(globalVoiceId) && string.IsNullOrWhiteSpace(koreanVoiceId))
            {
                _preferences.Set(koreanKey, EdgeTtsVoiceCatalog.NormalizeVoiceId(globalVoiceId, "Korean"));
            }

            _preferences.Set(migrationV2Key, true);
        }
    }

    private void NormalizeStoredVoicePreferences()
    {
        const string migrationKey = "edge_tts_voice_normalization_complete";
        if (_preferences.Get(migrationKey, false))
        {
            return;
        }

        var globalVoiceId = _preferences.Get(KEY_GLOBAL_VOICE_ID, string.Empty);
        if (!string.IsNullOrWhiteSpace(globalVoiceId))
        {
            _preferences.Set(KEY_GLOBAL_VOICE_ID, EdgeTtsVoiceCatalog.NormalizeVoiceId(globalVoiceId));
        }

        foreach (var language in DefaultVoicesByLanguage.Keys)
        {
            var key = KEY_VOICE_PREFIX + language;
            var voiceId = _preferences.Get(key, string.Empty);
            if (!string.IsNullOrWhiteSpace(voiceId))
            {
                _preferences.Set(key, EdgeTtsVoiceCatalog.NormalizeVoiceId(voiceId, language));
            }
        }

        _preferences.Set(migrationKey, true);
        _logger.LogInformation("Edge TTS voice normalization complete");
    }

    public void ResetToDefault()
    {
        VoiceId = DEFAULT_VOICE_ID;

        foreach (var language in DefaultVoicesByLanguage.Keys)
        {
            _preferences.Remove(KEY_VOICE_PREFIX + language);
        }

        _logger.LogInformation("Speech voice preferences reset to defaults");
    }

    public void ResetLanguageToDefault(string language)
    {
        _preferences.Remove(KEY_VOICE_PREFIX + language);
        _logger.LogInformation("Voice preference for {Language} reset to default", language);
    }
}
