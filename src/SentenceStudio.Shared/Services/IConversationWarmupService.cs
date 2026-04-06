using SentenceStudio.Models;

namespace SentenceStudio.Services;

public interface IConversationWarmupService
{
    void QueueWarmup(LearningResource resource, string? targetLanguage = null);
}
