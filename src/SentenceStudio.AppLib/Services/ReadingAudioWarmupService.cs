using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SentenceStudio.Models;

namespace SentenceStudio.Services;

public sealed class ReadingAudioWarmupService : IDisposable, IReadingAudioWarmupService
{
    private readonly ElevenLabsSpeechService _speechService;
    private readonly ILogger<ReadingAudioWarmupService> _logger;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ConcurrentQueue<LearningResource> _queue = new();
    private readonly ConcurrentDictionary<string, byte> _pendingKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _warmupTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Task _workerTask;

    public ReadingAudioWarmupService(
        ElevenLabsSpeechService speechService,
        ILogger<ReadingAudioWarmupService> logger)
    {
        _speechService = speechService;
        _logger = logger;
        _workerTask = Task.Run(ProcessQueueAsync);
    }

    public void QueueWarmup(LearningResource resource)
    {
        if (!ShouldWarmup(resource))
        {
            return;
        }

        var normalizedResource = CreateWarmupCopy(resource);
        var cacheKey = _speechService.GetTimestampedAudioCacheKey(normalizedResource);

        if (_speechService.HasTimestampedAudioCache(normalizedResource))
        {
            return;
        }

        _warmupTasks.TryAdd(
            cacheKey,
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));

        if (!_pendingKeys.TryAdd(cacheKey, 0))
        {
            return;
        }

        _queue.Enqueue(normalizedResource);
        _signal.Release();
    }

    public bool IsWarmupPending(LearningResource resource)
    {
        if (!ShouldWarmup(resource))
        {
            return false;
        }

        var cacheKey = _speechService.GetTimestampedAudioCacheKey(resource);
        return _pendingKeys.ContainsKey(cacheKey) || _warmupTasks.ContainsKey(cacheKey);
    }

    public async Task<bool> WaitForWarmupAsync(
        LearningResource resource,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (!ShouldWarmup(resource))
        {
            return false;
        }

        if (_speechService.HasTimestampedAudioCache(resource))
        {
            return true;
        }

        var cacheKey = _speechService.GetTimestampedAudioCacheKey(resource);
        if (!_warmupTasks.TryGetValue(cacheKey, out var warmupTask))
        {
            return false;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delayTask = Task.Delay(timeout, timeoutCts.Token);
        var completedTask = await Task.WhenAny(warmupTask.Task, delayTask);

        if (completedTask == warmupTask.Task)
        {
            timeoutCts.Cancel();
            return await warmupTask.Task;
        }

        return _speechService.HasTimestampedAudioCache(resource);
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

            while (_queue.TryDequeue(out var resource))
            {
                var cacheKey = _speechService.GetTimestampedAudioCacheKey(resource);
                var warmupTask = _warmupTasks.GetOrAdd(
                    cacheKey,
                    static _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));

                try
                {
                    if (_speechService.HasTimestampedAudioCache(resource))
                    {
                        warmupTask.TrySetResult(true);
                        continue;
                    }

                    using var warmupCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
                    warmupCts.CancelAfter(TimeSpan.FromMinutes(10));

                    _logger.LogInformation(
                        "Pre-warming reading audio cache for resource {ResourceId} ({Title})",
                        resource.Id,
                        resource.Title);

                    await _speechService.GenerateTimestampedAudioAsync(resource, cancellationToken: warmupCts.Token);

                    _logger.LogInformation(
                        "Finished pre-warming reading audio cache for resource {ResourceId}",
                        resource.Id);
                    warmupTask.TrySetResult(true);
                }
                catch (OperationCanceledException) when (!_shutdownCts.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        "Timed out while pre-warming reading audio cache for resource {ResourceId}",
                        resource.Id);
                    warmupTask.TrySetResult(_speechService.HasTimestampedAudioCache(resource));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to pre-warm reading audio cache for resource {ResourceId}",
                        resource.Id);
                    warmupTask.TrySetResult(false);
                }
                finally
                {
                    _pendingKeys.TryRemove(cacheKey, out _);
                    _warmupTasks.TryRemove(cacheKey, out _);
                }
            }
        }
    }

    private static bool ShouldWarmup(LearningResource? resource)
    {
        if (resource is null || string.IsNullOrWhiteSpace(resource.Id) || string.IsNullOrWhiteSpace(resource.Transcript))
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
}
