using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SentenceStudio.Models;
using SentenceStudio.Shared.Models;

namespace SentenceStudio.Services;

public partial class ConversationService
{
    public async Task PrewarmResourceConversationAsync(
        LearningResource resource,
        string? targetLanguage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);

        if (string.IsNullOrWhiteSpace(resource.Id))
        {
            throw new ArgumentException("A saved resource is required before prewarming a conversation.", nameof(resource));
        }

        var resolvedTargetLanguage = await ResolveResourceConversationTargetLanguageAsync(resource, targetLanguage);
        var nativeLanguage = await ResolveNativeLanguageAsync();
        var normalizedTranscript = await NormalizeResourceTranscriptAsync(resource, resolvedTargetLanguage);

        if (string.IsNullOrWhiteSpace(normalizedTranscript))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        await GetOrCreateResourceConversationLessonAsync(
            resource,
            normalizedTranscript,
            resolvedTargetLanguage,
            nativeLanguage,
            cancellationToken);
    }

    private async Task<ResourceConversationLessonCache> GetOrCreateResourceConversationLessonAsync(
        LearningResource resource,
        string normalizedTranscript,
        string targetLanguage,
        string nativeLanguage,
        CancellationToken cancellationToken = default)
    {
        var cachePath = GetResourceConversationCachePath(resource, normalizedTranscript, targetLanguage, nativeLanguage);
        var cachedLesson = await TryLoadResourceConversationLessonAsync(cachePath, cancellationToken);
        if (cachedLesson is not null)
        {
            return cachedLesson;
        }

        var pack = await BuildResourceConversationPackAsync(
            resource,
            normalizedTranscript,
            targetLanguage,
            nativeLanguage);

        var openingState = CreateInitialResourceConversationState(resource, targetLanguage, pack);
        var openingMessage = await GenerateResourceOpeningAsync(openingState);

        var lesson = new ResourceConversationLessonCache
        {
            ResourceId = resource.Id,
            TargetLanguage = targetLanguage,
            NativeLanguage = nativeLanguage,
            TranscriptHash = ComputeResourceConversationTranscriptHash(normalizedTranscript),
            OpeningMessage = string.IsNullOrWhiteSpace(openingMessage)
                ? BuildFallbackOpening(openingState)
                : openingMessage,
            Pack = pack,
            GeneratedAt = DateTime.UtcNow
        };

        await SaveResourceConversationLessonAsync(cachePath, lesson, cancellationToken);
        return lesson;
    }

    private async Task<ResourceConversationLessonCache?> TryLoadResourceConversationLessonAsync(
        string cachePath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(cachePath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(cachePath, cancellationToken);
            return JsonSerializer.Deserialize<ResourceConversationLessonCache>(json, ResourceConversationJsonOptions);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load cached conversation lesson from {CachePath}", cachePath);
            return null;
        }
    }

    private async Task SaveResourceConversationLessonAsync(
        string cachePath,
        ResourceConversationLessonCache lesson,
        CancellationToken cancellationToken)
    {
        try
        {
            var cacheDirectory = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrWhiteSpace(cacheDirectory))
            {
                Directory.CreateDirectory(cacheDirectory);
            }

            var json = JsonSerializer.Serialize(lesson, ResourceConversationJsonOptions);
            await File.WriteAllTextAsync(cachePath, json, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to cache resource conversation lesson at {CachePath}", cachePath);
        }
    }

    private string GetResourceConversationCachePath(
        LearningResource resource,
        string normalizedTranscript,
        string targetLanguage,
        string nativeLanguage)
    {
        var cacheDirectory = Path.Combine(_fileSystem.AppDataDirectory, "conversation-packs");
        var transcriptHash = ComputeResourceConversationTranscriptHash(normalizedTranscript);
        var targetToken = NormalizeConversationCacheToken(targetLanguage, "target");
        var nativeToken = NormalizeConversationCacheToken(nativeLanguage, "native");
        var fileName = $"resource-conversation-v2_{resource.Id}_{transcriptHash}_{targetToken}_{nativeToken}.json";
        return Path.Combine(cacheDirectory, fileName);
    }

    private static string ComputeResourceConversationTranscriptHash(string normalizedTranscript)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedTranscript.Trim()));
        return Convert.ToHexString(bytes[..8]).ToLowerInvariant();
    }

    private static string NormalizeConversationCacheToken(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var builder = new StringBuilder();
        foreach (var character in value.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(character);
            }
            else if (builder.Length == 0 || builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var normalized = builder.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(normalized)
            ? fallback
            : normalized;
    }

    private sealed class ResourceConversationLessonCache
    {
        public string ResourceId { get; set; } = string.Empty;
        public string TargetLanguage { get; set; } = string.Empty;
        public string NativeLanguage { get; set; } = string.Empty;
        public string TranscriptHash { get; set; } = string.Empty;
        public string OpeningMessage { get; set; } = string.Empty;
        public ResourceConversationPack Pack { get; set; } = new();
        public DateTime GeneratedAt { get; set; }
    }
}
