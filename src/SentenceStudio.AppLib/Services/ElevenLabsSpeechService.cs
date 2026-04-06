using ElevenLabs;
using System.Globalization;
using ElevenLabs.Models;
using ElevenLabs.TextToSpeech;
using ElevenLabs.Voices;
using Microsoft.Extensions.Logging;
using SentenceStudio.Abstractions;
using SentenceStudio.Contracts.Speech;
using SentenceStudio.Models;
using SentenceStudio.Services.Api;
using SentenceStudio.Services.Speech;
using System.Reflection;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace SentenceStudio.Services;

/// <summary>
/// Compatibility shell for the legacy ElevenLabs service name.
/// Internally this now synthesizes speech through the API-backed Edge TTS provider.
/// </summary>
public static class Voices
{
    public const string HyunBin = "ko-KR-HyunsuMultilingualNeural";
    public const string DoHyeon = "ko-KR-InJoonNeural";
    public const string YohanKoo = "ko-KR-HyunsuMultilingualNeural";
    public const string Jina = "ko-KR-SunHiNeural";
    public const string JiYoung = "ko-KR-SunHiNeural";
    public const string Jennie = "ko-KR-SunHiNeural";
    public const string Yuna = "ko-KR-SunHiNeural";
    public const string Rachel = "en-US-EmmaMultilingualNeural";
    public const string Antoni = "en-US-AndrewMultilingualNeural";
    public const string Elli = "en-US-AvaMultilingualNeural";
    public const string Adam = "en-US-BrianMultilingualNeural";
    public const string Dorothy = "en-GB-SoniaNeural";
}

public class ElevenLabsSpeechService
{
    private static readonly ConstructorInfo TimestampedTranscriptCharacterConstructor =
        typeof(TimestampedTranscriptCharacter).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            new[] { typeof(string), typeof(double), typeof(double) },
            modifiers: null)
        ?? throw new InvalidOperationException("TimestampedTranscriptCharacter constructor was not found.");

    private readonly ISpeechApiClient _speechApiClient;
    private readonly ILogger<ElevenLabsSpeechService> _logger;
    private readonly IFileSystemService _fileSystem;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _timestampedAudioLocks =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _voicesInitialized;

    public Dictionary<string, string> VoiceOptions { get; } =
        new(EdgeTtsVoiceCatalog.FriendlyAliases, StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> VoiceDisplayNames { get; } = new()
    {
        ["echo"] = "Emma (English)",
        ["nova"] = "Ava (English)",
        ["onyx"] = "Andrew (English)",
        ["shimmer"] = "Brian (English)",
        ["fable"] = "Sonia (British English)",
        ["jiyoung"] = "SunHi (Korean)",
        ["hyunbin"] = "Hyunsu (Korean)",
        ["dohyeon"] = "InJoon (Korean)"
    };

    public string DefaultVoiceId { get; } = EdgeTtsVoiceCatalog.DefaultGlobalVoiceId;

    public ElevenLabsSpeechService(
        ISpeechApiClient speechApiClient,
        ILogger<ElevenLabsSpeechService> logger,
        IFileSystemService fileSystem)
    {
        _speechApiClient = speechApiClient;
        _logger = logger;
        _fileSystem = fileSystem;
        Directory.CreateDirectory(_fileSystem.AppDataDirectory);
    }

    public Task InitializeVoicesAsync()
    {
        _voicesInitialized = true;
        return Task.CompletedTask;
    }

    [Obsolete("Use GenerateTimestampedAudioAsync for better performance and synchronization")]
    public async Task<Stream> TextToSpeechAsync(
        string text,
        string voiceId = "echo",
        float stability = 0.75f,
        float similarityBoost = 0.75f,
        float speed = 1.0f,
        string? previousText = null,
        string? nextText = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var normalizedVoiceId = EdgeTtsVoiceCatalog.NormalizeVoiceId(voiceId);
            var response = await _speechApiClient.SynthesizeAsync(
                new SynthesizeRequest
                {
                    Text = text,
                    VoiceId = normalizedVoiceId,
                    Speed = speed
                },
                cancellationToken);

            if (!TryExtractAudioBytes(response.AudioUrl, out var audioBytes))
            {
                _logger.LogWarning("Speech synthesis returned no audio for voice {VoiceId}", normalizedVoiceId);
                return Stream.Null;
            }

            return new MemoryStream(audioBytes, writable: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in TextToSpeechAsync for voice {VoiceId}", voiceId);
            return Stream.Null;
        }
    }

    public async Task<TimestampedAudioResult> GenerateTimestampedAudioAsync(
        LearningResource resource,
        string? spokenTranscript = null,
        string voiceId = "jiyoung",
        float stability = 0.5f,
        float similarityBoost = 0.75f,
        float speed = 1.0f,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transcriptText = ResolveTranscriptText(resource, spokenTranscript);
        var normalizedVoiceId = EdgeTtsVoiceCatalog.NormalizeVoiceId(voiceId, resource.Language);
        var cacheKey = GetTimestampedAudioCacheKey(resource, spokenTranscript, voiceId, speed);
        var cacheFilePath = Path.Combine(_fileSystem.AppDataDirectory, $"{cacheKey}.mp3");
        var cacheMetaPath = Path.Combine(_fileSystem.AppDataDirectory, $"{cacheKey}.json");

        var cachedResult = await TryLoadCachedTimestampedAudioAsync(
            cacheFilePath,
            cacheMetaPath,
            cancellationToken);
        if (cachedResult is not null)
        {
            _logger.LogDebug("Timestamped audio cache hit for resource {ResourceId}", resource.Id);
            return cachedResult;
        }

        var generationLock = _timestampedAudioLocks.GetOrAdd(cacheKey, static _ => new SemaphoreSlim(1, 1));
        await generationLock.WaitAsync(cancellationToken);
        try
        {
            cachedResult = await TryLoadCachedTimestampedAudioAsync(
                cacheFilePath,
                cacheMetaPath,
                cancellationToken);
            if (cachedResult is not null)
            {
                _logger.LogDebug("Timestamped audio cache hit after wait for resource {ResourceId}", resource.Id);
                return cachedResult;
            }

            var response = await _speechApiClient.SynthesizeAsync(
                new SynthesizeRequest
                {
                    Text = transcriptText,
                    VoiceId = normalizedVoiceId,
                    Speed = speed,
                    IncludeSubtitles = true
                },
                cancellationToken);

            if (!TryExtractAudioBytes(response.AudioUrl, out var audioBytes))
            {
                throw new InvalidOperationException("Speech synthesis did not return any audio.");
            }

            var estimatedDuration = EstimateDurationSeconds(transcriptText, speed, response.SubtitlesVtt);
            var characters = BuildCharacterTimings(transcriptText, response.SubtitlesVtt, estimatedDuration);
            var duration = TimeSpan.FromSeconds(characters.Length > 0
                ? characters[^1].EndTime
                : estimatedDuration);

            var result = new TimestampedAudioResult
            {
                AudioData = new ReadOnlyMemory<byte>(audioBytes),
                Characters = characters,
                Duration = duration,
                CacheFilePath = cacheFilePath
            };

            await CacheTimestampedAudioAsync(result, cacheFilePath, cacheMetaPath, cancellationToken);
            return result;
        }
        finally
        {
            generationLock.Release();
        }
    }

    public string GetTimestampedAudioCacheKey(
        LearningResource resource,
        string? spokenTranscript = null,
        string voiceId = "jiyoung",
        float speed = 1.0f)
    {
        var transcriptText = ResolveTranscriptText(resource, spokenTranscript);
        var normalizedVoiceId = EdgeTtsVoiceCatalog.NormalizeVoiceId(voiceId, resource.Language);
        var transcriptHash = ComputeStableHash(transcriptText);
        return $"timestamped_{resource.Id}_{normalizedVoiceId}_{speed:F1}_{transcriptHash}";
    }

    public bool HasTimestampedAudioCache(
        LearningResource resource,
        string? spokenTranscript = null,
        string voiceId = "jiyoung",
        float speed = 1.0f)
    {
        if (resource == null || string.IsNullOrWhiteSpace(resource.Id))
        {
            return false;
        }

        var cacheKey = GetTimestampedAudioCacheKey(resource, spokenTranscript, voiceId, speed);
        var cacheFilePath = Path.Combine(_fileSystem.AppDataDirectory, $"{cacheKey}.mp3");
        var cacheMetaPath = Path.Combine(_fileSystem.AppDataDirectory, $"{cacheKey}.json");
        return File.Exists(cacheFilePath) && File.Exists(cacheMetaPath);
    }

    private static string ComputeStableHash(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant()[..12];
    }

    private static string ResolveTranscriptText(LearningResource resource, string? spokenTranscript)
    {
        var transcript = string.IsNullOrWhiteSpace(spokenTranscript)
            ? resource?.Transcript
            : spokenTranscript;

        if (resource == null || string.IsNullOrWhiteSpace(transcript))
        {
            throw new ArgumentException("Learning resource must contain a transcript.", nameof(resource));
        }

        return transcript!;
    }

    public async Task<List<Voice>> GetVoicesAsync()
    {
        await InitializeVoicesAsync();
        return new List<Voice>();
    }

    private async Task<TimestampedAudioResult?> TryLoadCachedTimestampedAudioAsync(
        string cacheFilePath,
        string cacheMetaPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(cacheFilePath) || !File.Exists(cacheMetaPath))
        {
            return null;
        }

        try
        {
            var metaJson = await File.ReadAllTextAsync(cacheMetaPath, cancellationToken);
            var cachedResult = System.Text.Json.JsonSerializer.Deserialize<TimestampedAudioResult>(metaJson);
            if (cachedResult is null)
            {
                return null;
            }

            var audioData = await File.ReadAllBytesAsync(cacheFilePath, cancellationToken);
            cachedResult.AudioData = new ReadOnlyMemory<byte>(audioData);
            cachedResult.CacheFilePath = cacheFilePath;
            return cachedResult;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load cached timestamped audio");
            return null;
        }
    }

    private async Task CacheTimestampedAudioAsync(
        TimestampedAudioResult result,
        string cacheFilePath,
        string cacheMetaPath,
        CancellationToken cancellationToken)
    {
        try
        {
            await File.WriteAllBytesAsync(cacheFilePath, result.AudioData.ToArray(), cancellationToken);
            var metaData = new TimestampedAudioResult
            {
                AudioData = ReadOnlyMemory<byte>.Empty,
                Characters = result.Characters,
                Duration = result.Duration,
                CacheFilePath = result.CacheFilePath
            };

            var metaJson = System.Text.Json.JsonSerializer.Serialize(metaData);
            await File.WriteAllTextAsync(cacheMetaPath, metaJson, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to cache timestamped audio");
        }
    }

    private static bool TryExtractAudioBytes(string? audioUrl, out byte[] audioBytes)
    {
        audioBytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(audioUrl))
        {
            return false;
        }

        var delimiter = audioUrl.IndexOf(',');
        if (delimiter < 0 || delimiter == audioUrl.Length - 1)
        {
            return false;
        }

        try
        {
            audioBytes = Convert.FromBase64String(audioUrl[(delimiter + 1)..]);
            return audioBytes.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static TimestampedTranscriptCharacter[] BuildCharacterTimings(
        string transcript,
        string? subtitlesVtt,
        double fallbackDurationSeconds)
    {
        if (string.IsNullOrEmpty(transcript))
        {
            return Array.Empty<TimestampedTranscriptCharacter>();
        }

        var characters = transcript
            .Select(character => CreateCharacterTiming(character.ToString(), 0, 0))
            .ToArray();

        var cues = ParseSubtitleCues(subtitlesVtt);
        if (cues.Count == 0)
        {
            DistributeRange(characters, 0, characters.Length - 1, 0, fallbackDurationSeconds);
            return characters;
        }

        var transcriptIndex = 0;
        var lastEndTime = 0.0;
        var sentences = SentenceTimingCalculator.SplitIntoSentences(transcript);
        var assignments = 0;

        for (int i = 0; i < sentences.Count && i < cues.Count; i++)
        {
            var sentenceText = sentences[i];
            var searchText = transcript.IndexOf(sentenceText, transcriptIndex, StringComparison.Ordinal) >= 0
                ? sentenceText
                : sentenceText.TrimEnd('.', '!', '?', '?', '?', '?');

            var startIndex = transcript.IndexOf(searchText, transcriptIndex, StringComparison.Ordinal);
            if (startIndex < 0)
            {
                continue;
            }

            var endIndex = Math.Min(characters.Length - 1, startIndex + searchText.Length - 1);
            var cue = cues[i];

            if (startIndex > transcriptIndex)
            {
                DistributeRange(characters, transcriptIndex, startIndex - 1, lastEndTime, cue.StartTime);
            }

            DistributeRange(characters, startIndex, endIndex, cue.StartTime, cue.EndTime);
            assignments++;
            transcriptIndex = endIndex + 1;
            lastEndTime = cue.EndTime;
        }

        if (assignments == 0)
        {
            DistributeRange(characters, 0, characters.Length - 1, 0, fallbackDurationSeconds);
            return characters;
        }

        if (transcriptIndex < characters.Length)
        {
            var endTime = Math.Max(lastEndTime + 0.1, fallbackDurationSeconds);
            DistributeRange(characters, transcriptIndex, characters.Length - 1, lastEndTime, endTime);
        }

        EnsureMonotonic(characters, fallbackDurationSeconds);
        return characters;
    }

    private static List<SubtitleCue> ParseSubtitleCues(string? subtitlesVtt)
    {
        var cues = new List<SubtitleCue>();
        if (string.IsNullOrWhiteSpace(subtitlesVtt))
        {
            return cues;
        }

        var lines = subtitlesVtt
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("-->", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = lines[i].Split("-->", StringSplitOptions.TrimEntries);
            if (parts.Length != 2 ||
                !TryParseSubtitleTimestamp(parts[0], out var startTime) ||
                !TryParseSubtitleTimestamp(parts[1], out var endTime))
            {
                continue;
            }

            var textLines = new List<string>();
            for (var j = i + 1; j < lines.Length && !string.IsNullOrWhiteSpace(lines[j]); j++)
            {
                textLines.Add(lines[j].Trim());
                i = j;
            }

            var text = string.Join(" ", textLines).Trim();
            if (!string.IsNullOrEmpty(text))
            {
                cues.Add(new SubtitleCue(startTime, endTime, text));
            }
        }

        return cues;
    }

    private static bool TryParseSubtitleTimestamp(string value, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = value.Trim().Replace(',', '.');
        var parts = normalized.Split(':');
        if (parts.Length != 3)
        {
            return false;
        }

        if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var secPart) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutePart) ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hourPart))
        {
            return false;
        }

        seconds = (hourPart * 3600) + (minutePart * 60) + secPart;
        return true;
    }

    private static void DistributeRange(
        TimestampedTranscriptCharacter[] characters,
        int startIndex,
        int endIndex,
        double startTime,
        double endTime)
    {
        if (characters.Length == 0 || startIndex < 0 || endIndex < startIndex)
        {
            return;
        }

        startIndex = Math.Max(0, startIndex);
        endIndex = Math.Min(characters.Length - 1, endIndex);

        var count = endIndex - startIndex + 1;
        var safeEnd = Math.Max(endTime, startTime + 0.01);
        var sliceDuration = (safeEnd - startTime) / Math.Max(count, 1);

        for (var i = 0; i < count; i++)
        {
            var currentIndex = startIndex + i;
            var character = characters[currentIndex].Character;
            characters[currentIndex] = CreateCharacterTiming(
                character,
                startTime + (sliceDuration * i),
                startTime + (sliceDuration * (i + 1)));
        }
    }

    private static void EnsureMonotonic(TimestampedTranscriptCharacter[] characters, double fallbackDurationSeconds)
    {
        if (characters.Length == 0)
        {
            return;
        }

        var fallbackStep = Math.Max(fallbackDurationSeconds / Math.Max(characters.Length, 1), 0.02);
        var nextStart = 0.0;

        for (var i = 0; i < characters.Length; i++)
        {
            var character = characters[i].Character;
            var startTime = characters[i].StartTime;
            var endTime = characters[i].EndTime;

            if (endTime <= startTime)
            {
                startTime = nextStart;
                endTime = nextStart + fallbackStep;
            }
            else if (startTime < nextStart)
            {
                var duration = Math.Max(endTime - startTime, fallbackStep);
                startTime = nextStart;
                endTime = nextStart + duration;
            }

            characters[i] = CreateCharacterTiming(character, startTime, endTime);
            nextStart = endTime;
        }
    }

    private static double EstimateDurationSeconds(string transcript, float speed, string? subtitlesVtt)
    {
        var cues = ParseSubtitleCues(subtitlesVtt);
        if (cues.Count > 0)
        {
            return Math.Max(cues[^1].EndTime, 0.1);
        }

        var effectiveSpeed = Math.Clamp(speed, 0.5f, 2.0f);
        return Math.Max(0.8, transcript.Length / (12.0 * effectiveSpeed));
    }

    private static TimestampedTranscriptCharacter CreateCharacterTiming(string character, double startTime, double endTime)
    {
        return (TimestampedTranscriptCharacter)TimestampedTranscriptCharacterConstructor.Invoke(new object[]
        {
            character,
            startTime,
            endTime
        });
    }

    private sealed record SubtitleCue(double StartTime, double EndTime, string Text);
}

