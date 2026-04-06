using SentenceStudio.Models;

namespace SentenceStudio.Services;

public interface IReadingAudioWarmupService
{
    void QueueWarmup(LearningResource resource);
    bool IsWarmupPending(LearningResource resource);
    Task<bool> WaitForWarmupAsync(
        LearningResource resource,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}
