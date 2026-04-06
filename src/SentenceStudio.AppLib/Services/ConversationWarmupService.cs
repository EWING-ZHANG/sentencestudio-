using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using SentenceStudio.Models;

namespace SentenceStudio.Services;

public sealed class ConversationWarmupService : IDisposable, IConversationWarmupService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<ConversationWarmupService> _logger;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ConcurrentQueue<ConversationWarmupRequest> _queue = new();
    private readonly ConcurrentDictionary<string, byte> _pendingKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Task _workerTask;

    public ConversationWarmupService(
        IServiceProvider serviceProvider,
        ILogger<ConversationWarmupService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _workerTask = Task.Run(ProcessQueueAsync);
    }

    public void QueueWarmup(LearningResource resource, string? targetLanguage = null)
    {
        if (!ShouldWarmup(resource))
        {
            return;
        }

        var request = new ConversationWarmupRequest(
            CreateWarmupCopy(resource),
            NormalizeLanguage(targetLanguage));

        var requestKey = BuildRequestKey(request);
        if (!_pendingKeys.TryAdd(requestKey, 0))
        {
            return;
        }

        _queue.Enqueue(request);
        _signal.Release();
    }

    private async Task ProcessQueueAsync()
    {
        while (!_shutdownCts.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(_shutdownCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            while (_queue.TryDequeue(out var request))
            {
                var requestKey = BuildRequestKey(request);

                try
                {
                    using var warmupCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
                    warmupCts.CancelAfter(TimeSpan.FromMinutes(5));

                    _logger.LogInformation(
                        "Pre-warming conversation pack for resource {ResourceId} ({Title})",
                        request.Resource.Id,
                        request.Resource.Title);

                    var conversationService = _serviceProvider.GetRequiredService<ConversationService>();
                    await conversationService.PrewarmResourceConversationAsync(
                        request.Resource,
                        request.TargetLanguage,
                        warmupCts.Token);

                    _logger.LogInformation(
                        "Finished pre-warming conversation pack for resource {ResourceId}",
                        request.Resource.Id);
                }
                catch (OperationCanceledException) when (!_shutdownCts.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        "Timed out while pre-warming conversation pack for resource {ResourceId}",
                        request.Resource.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to pre-warm conversation pack for resource {ResourceId}",
                        request.Resource.Id);
                }
                finally
                {
                    _pendingKeys.TryRemove(requestKey, out _);
                }
            }
        }
    }

    private static bool ShouldWarmup(LearningResource? resource)
    {
        if (resource is null ||
            string.IsNullOrWhiteSpace(resource.Id) ||
            string.IsNullOrWhiteSpace(resource.Transcript))
        {
            return false;
        }

        return !string.Equals(resource.MediaType, "Vocabulary List", StringComparison.OrdinalIgnoreCase);
    }

    private static LearningResource CreateWarmupCopy(LearningResource resource) =>
        new()
        {
            Id = resource.Id,
            Title = resource.Title,
            Language = resource.Language,
            MediaType = resource.MediaType,
            Transcript = resource.Transcript,
            CreatedAt = resource.CreatedAt,
            UpdatedAt = resource.UpdatedAt
        };

    private static string BuildRequestKey(ConversationWarmupRequest request)
    {
        var transcript = (request.Resource.Transcript ?? string.Empty).Trim();
        var transcriptHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(transcript))[..8]).ToLowerInvariant();
        var targetLanguage = NormalizeLanguage(request.TargetLanguage) ?? "default";
        return $"{request.Resource.Id}|{transcriptHash}|{targetLanguage}";
    }

    private static string? NormalizeLanguage(string? language)
    {
        return string.IsNullOrWhiteSpace(language)
            ? null
            : language.Trim();
    }

    public void Dispose()
    {
        if (!_shutdownCts.IsCancellationRequested)
        {
            _shutdownCts.Cancel();
        }

        _signal.Release();

        try
        {
            _workerTask.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
        }

        _signal.Dispose();
        _shutdownCts.Dispose();
    }

    private readonly record struct ConversationWarmupRequest(
        LearningResource Resource,
        string? TargetLanguage);
}
