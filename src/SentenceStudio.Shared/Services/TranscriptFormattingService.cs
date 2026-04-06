using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Scriban;
using SentenceStudio.Abstractions;

namespace SentenceStudio.Services;

/// <summary>
/// Service for cleaning up and formatting transcripts using language-specific rules and optional AI polish.
/// </summary>
public class TranscriptFormattingService
{
    private readonly AiService _aiService;
    private readonly IEnumerable<ILanguageSegmenter> _segmenters;
    private readonly Dictionary<string, string> _aiPolishCache = new();
    private readonly ILogger<TranscriptFormattingService> _logger;
    private readonly IFileSystemService _fileSystem;

    public TranscriptFormattingService(
        AiService aiService,
        IEnumerable<ILanguageSegmenter> segmenters,
        ILogger<TranscriptFormattingService> logger,
        IFileSystemService fileSystem)
    {
        _aiService = aiService;
        _segmenters = segmenters;
        _logger = logger;
        _fileSystem = fileSystem;

        _logger.LogDebug("TranscriptFormattingService initialized with {SegmenterCount} segmenters", _segmenters.Count());
        foreach (var segmenter in _segmenters)
        {
            _logger.LogDebug("Segmenter available: {LanguageName} ({LanguageCode})", segmenter.LanguageName, segmenter.LanguageCode);
        }
    }

    /// <summary>
    /// Smart cleanup of transcript text using language-specific rules.
    /// </summary>
    public string SmartCleanup(string transcript, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return transcript;

        _logger.LogDebug("SmartCleanup called for language {Language}", language ?? "(none)");

        var segmenter = GetSegmenterForLanguage(language);
        var lines = transcript.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

        var result = new StringBuilder();
        var currentParagraph = new StringBuilder();

        for (var i = 0; i < lines.Length; i++)
        {
            var currentLine = lines[i].Trim();
            var nextLine = i < lines.Length - 1 ? lines[i + 1].Trim() : string.Empty;

            if (string.IsNullOrWhiteSpace(currentLine))
            {
                FlushParagraph(result, currentParagraph);
                continue;
            }

            var shouldPreserve = segmenter?.ShouldPreserveLineBreak(currentLine, nextLine) ?? true;
            if (shouldPreserve)
            {
                AppendWithSpace(currentParagraph, currentLine);
                FlushParagraph(result, currentParagraph);
            }
            else
            {
                AppendWithSpace(currentParagraph, currentLine);
            }
        }

        FlushParagraph(result, currentParagraph, appendBlankLine: false);

        var cleanedText = result.ToString();
        while (cleanedText.Contains("\n\n\n", StringComparison.Ordinal))
        {
            cleanedText = cleanedText.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        }

        _logger.LogDebug("SmartCleanup produced {Length} characters", cleanedText.Length);
        return cleanedText.Trim();
    }

    /// <summary>
    /// Normalizes transcript text for speech synthesis by removing layout-driven whitespace
    /// while preserving punctuation and sentence order.
    /// </summary>
    public string NormalizeForSpeech(string transcript, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return transcript;

        var cleaned = SmartCleanup(transcript, language)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        var normalizedLines = cleaned
            .Split('\n', StringSplitOptions.None)
            .Select(CollapseInlineWhitespace)
            .Where(line => !string.IsNullOrWhiteSpace(line));

        var joined = string.Join(' ', normalizedLines).Trim();
        return NormalizePunctuationSpacing(joined);
    }

    /// <summary>
    /// Polish transcript text using AI for better readability.
    /// </summary>
    public async Task<string> PolishWithAiAsync(string transcript, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return transcript;

        _logger.LogInformation("Transcript AI polish started for language {Language}", language ?? "(none)");

        var speakerMarkerCount = transcript.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
            .Count(line => line.TrimStart().StartsWith(">> ", StringComparison.Ordinal));

        var hash = ComputeHash(transcript);
        if (_aiPolishCache.TryGetValue(hash, out var cachedResult))
        {
            _logger.LogDebug("Using cached AI polish result");
            return cachedResult;
        }

        try
        {
            var prompt = string.Empty;
            using Stream templateStream = await _fileSystem.OpenAppPackageFileAsync("CleanTranscript.scriban-txt");
            using (var reader = new StreamReader(templateStream))
            {
                var template = Template.Parse(await reader.ReadToEndAsync());
                prompt = await template.RenderAsync(new
                {
                    video_title = (string?)null,
                    channel_name = (string?)null,
                    raw_transcript = transcript
                });
            }

            var polished = await _aiService.SendPrompt<string>(prompt);

            if (string.IsNullOrWhiteSpace(polished))
            {
                throw new InvalidOperationException("AI service returned an empty transcript polish result.");
            }

            var polishedSpeakerCount = polished.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
                .Count(line => line.TrimStart().StartsWith(">> ", StringComparison.Ordinal));

            if (speakerMarkerCount != polishedSpeakerCount)
            {
                _logger.LogWarning(
                    "Speaker marker count mismatch during AI polish. Input={InputCount}, Output={OutputCount}",
                    speakerMarkerCount,
                    polishedSpeakerCount);
            }

            _aiPolishCache[hash] = polished;
            _logger.LogInformation("Transcript AI polish complete ({Length} characters)", polished.Length);
            return polished;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Transcript AI polish failed");
            throw new Exception($"Failed to polish transcript with AI: {ex.Message}", ex);
        }
    }

    private ILanguageSegmenter? GetSegmenterForLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return null;

        var cleanLanguage = CleanLanguageString(language);

        foreach (var segmenter in _segmenters)
        {
            if (segmenter.LanguageName.Equals(cleanLanguage, StringComparison.OrdinalIgnoreCase) ||
                cleanLanguage.StartsWith(segmenter.LanguageName, StringComparison.OrdinalIgnoreCase) ||
                cleanLanguage.Contains(segmenter.LanguageName, StringComparison.OrdinalIgnoreCase) ||
                segmenter.LanguageCode.Equals(GetLanguageCode(cleanLanguage), StringComparison.OrdinalIgnoreCase))
            {
                return segmenter;
            }
        }

        _logger.LogWarning("No segmenter found for language {Language}", language);
        return null;
    }

    private static string CleanLanguageString(string language)
    {
        var parenIndex = language.IndexOf('(');
        if (parenIndex > 0)
        {
            language = language[..parenIndex];
        }

        var bracketIndex = language.IndexOf('[');
        if (bracketIndex > 0)
        {
            language = language[..bracketIndex];
        }

        return language
            .Replace(" - auto", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" - manual", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" auto-generated", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" (generated)", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    private static string GetLanguageCode(string language) => language switch
    {
        "Korean" => "ko",
        "English" => "en",
        "Spanish" => "es",
        "Japanese" => "ja",
        "Chinese" => "zh",
        "French" => "fr",
        "German" => "de",
        "Italian" => "it",
        "Portuguese" => "pt",
        "Russian" => "ru",
        _ => "en"
    };

    private static string ComputeHash(string text)
    {
        using var sha256 = SHA256.Create();
        var bytes = Encoding.UTF8.GetBytes(text);
        var hashBytes = sha256.ComputeHash(bytes);
        return Convert.ToBase64String(hashBytes);
    }

    public void ClearCache()
    {
        _aiPolishCache.Clear();
        _logger.LogDebug("Transcript formatting AI polish cache cleared");
    }

    private static void AppendWithSpace(StringBuilder builder, string text)
    {
        if (builder.Length > 0)
        {
            builder.Append(' ');
        }

        builder.Append(text);
    }

    private static void FlushParagraph(StringBuilder result, StringBuilder currentParagraph, bool appendBlankLine = true)
    {
        if (currentParagraph.Length == 0)
        {
            return;
        }

        result.AppendLine(currentParagraph.ToString().Trim());
        if (appendBlankLine)
        {
            result.AppendLine();
        }

        currentParagraph.Clear();
    }

    private static string CollapseInlineWhitespace(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private static string NormalizePunctuationSpacing(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var builder = new StringBuilder(text.Length);
        var previousWasSpace = false;

        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                if (builder.Length > 0 && !previousWasSpace)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }

                continue;
            }

            if (IsPunctuation(character) && builder.Length > 0 && builder[^1] == ' ')
            {
                builder.Length--;
            }

            builder.Append(character);
            previousWasSpace = false;
        }

        return builder.ToString().Trim();
    }

    private static bool IsPunctuation(char character)
    {
        return character is '.' or ',' or ';' or ':' or '!' or '?' or '?' or '?' or '?' or '?' or '?' or '?';
    }
}

