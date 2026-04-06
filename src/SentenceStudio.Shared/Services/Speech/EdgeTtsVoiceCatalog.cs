namespace SentenceStudio.Services.Speech;

public sealed record EdgeTtsVoiceDefinition(
    string VoiceId,
    string Name,
    string Language,
    string Gender,
    string Accent,
    string Description);

public static class EdgeTtsVoiceCatalog
{
    public const string DefaultEnglishVoiceId = "en-US-EmmaNeural";
    public const string DefaultGlobalVoiceId = DefaultEnglishVoiceId;
    public const string DefaultKoreanVoiceId = "ko-KR-SunHiNeural";
    public const string DefaultGermanVoiceId = "de-DE-SeraphinaMultilingualNeural";
    public const string DefaultFrenchVoiceId = "fr-FR-VivienneMultilingualNeural";
    public const string DefaultSpanishVoiceId = "es-ES-ElviraNeural";

    private static readonly IReadOnlyDictionary<string, EdgeTtsVoiceDefinition> Voices =
        new Dictionary<string, EdgeTtsVoiceDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            ["en-US-EmmaNeural"] = new("en-US-EmmaNeural", "Emma", "English", "Female", "American", "Cheerful, clear, conversational English voice."),
            ["en-US-EmmaMultilingualNeural"] = new("en-US-EmmaMultilingualNeural", "Emma Multilingual", "English", "Female", "American", "Cheerful, clear, conversational English voice with multilingual support."),
            ["en-US-AvaMultilingualNeural"] = new("en-US-AvaMultilingualNeural", "Ava", "English", "Female", "American", "Pleasant, caring, conversational English voice."),
            ["en-US-AndrewMultilingualNeural"] = new("en-US-AndrewMultilingualNeural", "Andrew", "English", "Male", "American", "Warm, confident, conversational English voice."),
            ["en-US-BrianMultilingualNeural"] = new("en-US-BrianMultilingualNeural", "Brian", "English", "Male", "American", "Approachable, casual English voice."),
            ["en-GB-SoniaNeural"] = new("en-GB-SoniaNeural", "Sonia", "English", "Female", "British", "Friendly British English voice."),
            ["ko-KR-SunHiNeural"] = new("ko-KR-SunHiNeural", "SunHi", "Korean", "Female", "Korean", "Friendly Korean female voice."),
            ["ko-KR-HyunsuMultilingualNeural"] = new("ko-KR-HyunsuMultilingualNeural", "Hyunsu", "Korean", "Male", "Korean", "Friendly Korean male multilingual voice."),
            ["ko-KR-InJoonNeural"] = new("ko-KR-InJoonNeural", "InJoon", "Korean", "Male", "Korean", "Friendly Korean male voice."),
            ["de-DE-SeraphinaMultilingualNeural"] = new("de-DE-SeraphinaMultilingualNeural", "Seraphina", "German", "Female", "German", "Friendly German multilingual voice."),
            ["de-DE-FlorianMultilingualNeural"] = new("de-DE-FlorianMultilingualNeural", "Florian", "German", "Male", "German", "Friendly German multilingual voice."),
            ["fr-FR-VivienneMultilingualNeural"] = new("fr-FR-VivienneMultilingualNeural", "Vivienne", "French", "Female", "French", "Friendly French multilingual voice."),
            ["fr-FR-RemyMultilingualNeural"] = new("fr-FR-RemyMultilingualNeural", "Remy", "French", "Male", "French", "Friendly French multilingual voice."),
            ["es-ES-ElviraNeural"] = new("es-ES-ElviraNeural", "Elvira", "Spanish", "Female", "Spanish", "Friendly Spanish female voice."),
            ["es-ES-AlvaroNeural"] = new("es-ES-AlvaroNeural", "Alvaro", "Spanish", "Male", "Spanish", "Friendly Spanish male voice.")
        };

    private static readonly IReadOnlyDictionary<string, string> AliasMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["echo"] = "en-US-EmmaNeural",
            ["nova"] = "en-US-AvaMultilingualNeural",
            ["onyx"] = "en-US-AndrewMultilingualNeural",
            ["shimmer"] = "en-US-BrianMultilingualNeural",
            ["fable"] = "en-GB-SoniaNeural",
            ["jiyoung"] = "ko-KR-SunHiNeural",
            ["yuna"] = "ko-KR-SunHiNeural",
            ["jennie"] = "ko-KR-SunHiNeural",
            ["jina"] = "ko-KR-SunHiNeural",
            ["hyunbin"] = "ko-KR-HyunsuMultilingualNeural",
            ["dohyeon"] = "ko-KR-InJoonNeural",
            ["yohankoo"] = "ko-KR-HyunsuMultilingualNeural"
        };

    private static readonly IReadOnlyDictionary<string, string> LegacyVoiceMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["21m00Tcm4TlvDq8ikWAM"] = "en-US-EmmaNeural",
            ["ED0k6LqFEfpMua5GXpMG"] = "en-US-AndrewMultilingualNeural",
            ["jsCqWAovK2LkecY7zXl4"] = "en-US-AvaMultilingualNeural",
            ["kgG8YXSrynzpPIncHKrx"] = "en-US-BrianMultilingualNeural",
            ["5Q0t7uMcjvnagumLfvZi"] = "en-GB-SoniaNeural",
            ["AW5wrnG1jVizOYY7R1Oo"] = "ko-KR-SunHiNeural",
            ["xi3rF0t7dg7uN2M0WUhr"] = "ko-KR-SunHiNeural",
            ["z6Kj0hecH20CdetSElRT"] = "ko-KR-SunHiNeural",
            ["sSoVF9lUgTGJz0Xz3J9y"] = "ko-KR-SunHiNeural",
            ["s07IwTCOrCDCaETjUVjx"] = "ko-KR-HyunsuMultilingualNeural",
            ["FQ3MuLxZh0jHcZmA5vW1"] = "ko-KR-InJoonNeural",
            ["4JJwo477JUAx3HV0T7n7"] = "ko-KR-HyunsuMultilingualNeural"
        };

    private static readonly IReadOnlyDictionary<string, string> DefaultVoicesByLanguage =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["English"] = DefaultEnglishVoiceId,
            ["Korean"] = DefaultKoreanVoiceId,
            ["German"] = DefaultGermanVoiceId,
            ["French"] = DefaultFrenchVoiceId,
            ["Spanish"] = DefaultSpanishVoiceId
        };

    public static IReadOnlyList<string> SupportedLanguages => DefaultVoicesByLanguage.Keys.ToList().AsReadOnly();

    public static IReadOnlyDictionary<string, string> FriendlyAliases => AliasMap;

    public static IReadOnlyDictionary<string, string> DefaultVoiceIdsByLanguage => DefaultVoicesByLanguage;

    public static string GetDefaultVoiceId(string? language)
    {
        if (!string.IsNullOrWhiteSpace(language) &&
            DefaultVoicesByLanguage.TryGetValue(language, out var defaultVoiceId))
        {
            return defaultVoiceId;
        }

        return DefaultGlobalVoiceId;
    }

    public static string NormalizeVoiceId(string? voiceId, string? language = null)
    {
        var requestedLanguage = string.IsNullOrWhiteSpace(language) ? null : language.Trim();

        if (!string.IsNullOrWhiteSpace(voiceId))
        {
            if (Voices.ContainsKey(voiceId))
            {
                return CoerceVoiceToLanguage(voiceId, requestedLanguage);
            }

            if (AliasMap.TryGetValue(voiceId, out var aliasMatch))
            {
                return CoerceVoiceToLanguage(aliasMatch, requestedLanguage);
            }

            if (LegacyVoiceMap.TryGetValue(voiceId, out var legacyMatch))
            {
                return CoerceVoiceToLanguage(legacyMatch, requestedLanguage);
            }
        }

        return GetDefaultVoiceId(requestedLanguage);
    }

    public static List<VoiceInfo> GetVoicesForLanguage(string language)
    {
        return Voices.Values
            .Where(voice => voice.Language.Equals(language, StringComparison.OrdinalIgnoreCase))
            .Select(ToVoiceInfo)
            .OrderBy(voice => voice.Name)
            .ToList();
    }

    private static VoiceInfo ToVoiceInfo(EdgeTtsVoiceDefinition voice) =>
        new()
        {
            VoiceId = voice.VoiceId,
            Name = voice.Name,
            Language = GetLanguageCode(voice.Language) ?? voice.Language,
            Gender = voice.Gender,
            Accent = voice.Accent,
            Description = voice.Description,
            Category = "EdgeTTS"
        };

    public static string? GetLanguageCode(string language)
    {
        return language.ToLowerInvariant() switch
        {
            "english" => "en",
            "korean" => "ko",
            "german" => "de",
            "french" => "fr",
            "spanish" => "es",
            _ => null
        };
    }

    private static string CoerceVoiceToLanguage(string resolvedVoiceId, string? requestedLanguage)
    {
        if (string.IsNullOrWhiteSpace(requestedLanguage))
        {
            return resolvedVoiceId;
        }

        if (Voices.TryGetValue(resolvedVoiceId, out var voiceDefinition) &&
            voiceDefinition.Language.Equals(requestedLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return resolvedVoiceId;
        }

        return GetDefaultVoiceId(requestedLanguage);
    }
}
