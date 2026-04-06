using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scriban;
using SentenceStudio.Data;
using SentenceStudio.Shared.Models;

namespace SentenceStudio.Services;

public partial class ConversationService
{
    private const int MaxResourceTopicsToPrompt = 5;
    private const int MaxResourceTeachingPointsToPrompt = 10;
    private const int MaxResourceChecksToPrompt = 4;
    private const int MaxResourceTransfersToPrompt = 4;

    private static readonly JsonSerializerOptions ResourceConversationJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<ResourceConversationSession> StartResourceConversationAsync(
        string resourceId,
        string? targetLanguage = null)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new ArgumentException("A resource id is required to start a text conversation.", nameof(resourceId));
        }

        try
        {
            var resourceRepo = _serviceProvider.GetRequiredService<LearningResourceRepository>();
            var resource = await resourceRepo.GetResourceAsync(resourceId)
                ?? throw new InvalidOperationException("The selected resource could not be found.");

            var resolvedTargetLanguage = await ResolveResourceConversationTargetLanguageAsync(resource, targetLanguage);
            var nativeLanguage = await ResolveNativeLanguageAsync();
            var normalizedTranscript = await NormalizeResourceTranscriptAsync(resource, resolvedTargetLanguage);

            if (string.IsNullOrWhiteSpace(normalizedTranscript))
            {
                throw new InvalidOperationException("The selected resource does not have transcript text to discuss.");
            }

            var lesson = await GetOrCreateResourceConversationLessonAsync(
                resource,
                normalizedTranscript,
                resolvedTargetLanguage,
                nativeLanguage);

            var state = CreateInitialResourceConversationState(resource, resolvedTargetLanguage, lesson.Pack);
            var openingMessage = string.IsNullOrWhiteSpace(lesson.OpeningMessage)
                ? BuildFallbackOpening(state)
                : lesson.OpeningMessage;
            var conversationId = await CreateConversationShellAsync(resolvedTargetLanguage);

            await SaveResourceConversationStateAsync(conversationId, state);

            return new ResourceConversationSession
            {
                ConversationId = conversationId,
                OpeningMessage = openingMessage,
                State = state
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in StartResourceConversationAsync for resource {ResourceId}", resourceId);
            throw new InvalidOperationException("Failed to start the text-based conversation.", ex);
        }
    }

    public async Task<ResourceConversationExchangeResult> ContinueResourceConversationAsync(
        string conversationId,
        List<ConversationChunk> chunks,
        string? targetLanguage = null)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            throw new ArgumentException("A conversation id is required to continue the text conversation.", nameof(conversationId));
        }

        try
        {
            var state = await LoadResourceConversationStateAsync(conversationId)
                ?? throw new InvalidOperationException("The text conversation state could not be loaded.");

            var resolvedTargetLanguage = string.IsNullOrWhiteSpace(targetLanguage)
                ? state.TargetLanguage
                : targetLanguage;

            if (string.IsNullOrWhiteSpace(resolvedTargetLanguage))
            {
                resolvedTargetLanguage = await ResolveTargetLanguageAsync(null);
            }

            var promptContext = BuildPromptContext(chunks);
            var prompt = await RenderTemplateAsync(
                "ContinueConversation.resource.scriban-txt",
                new
                {
                    target_language = resolvedTargetLanguage,
                    resource_title = state.Pack.ResourceTitle,
                    resource_summary = state.Pack.ResourceSummary,
                    topics = state.Pack.Topics.Take(MaxResourceTopicsToPrompt).Select(topic => new
                    {
                        id = topic.Id,
                        label = topic.Label,
                        why_it_matters = topic.WhyItMatters
                    }),
                    teaching_points = state.Pack.TeachingPoints.Take(MaxResourceTeachingPointsToPrompt).Select(point => new
                    {
                        id = point.Id,
                        item = point.Item,
                        kind = point.Kind,
                        meaning = point.Meaning,
                        example = point.Example
                    }),
                    comprehension_checks = state.Pack.ComprehensionChecks.Take(MaxResourceChecksToPrompt).Select(check => new
                    {
                        id = check.Id,
                        prompt = check.Prompt,
                        expected_idea = check.ExpectedIdea
                    }),
                    transfer_prompts = state.Pack.TransferPrompts.Take(MaxResourceTransfersToPrompt).Select(transfer => new
                    {
                        id = transfer.Id,
                        scenario = transfer.Scenario,
                        prompt = transfer.Prompt
                    }),
                    current_mode = state.CurrentMode,
                    difficulty = state.Difficulty,
                    learner_signal = state.LearnerSignal,
                    current_focus_id = state.CurrentFocusId,
                    current_focus_label = state.CurrentFocusLabel,
                    teacher_note = state.TeacherNote,
                    completed_teaching_points = state.CompletedTeachingPointIds,
                    completed_check_points = state.CompletedCheckPointIds,
                    covered_topics = state.CoveredTopicIds,
                    chunks = promptContext.RecentChunks.Select(chunk => new
                    {
                        author = chunk.Author,
                        text = chunk.Text
                    }),
                    has_summary = promptContext.HasSummary,
                    conversation_summary = promptContext.ConversationSummary
                });

            ResourceConversationTurnResponse? response;
            try
            {
                var responseJson = await _aiService.SendPrompt<string>(BuildResourceTurnJsonPrompt(prompt));
                response = ParseResourceConversationTurnResponse(responseJson);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Adaptive text conversation prompt failed for conversation {ConversationId}", conversationId);
                response = new ResourceConversationTurnResponse();
            }

            response ??= new ResourceConversationTurnResponse();
            response.Message = string.IsNullOrWhiteSpace(response.Message)
                ? BuildFallbackResourceReply(state)
                : NormalizeReplyMessage(response.Message);

            var updatedState = ApplyTurnResponse(state, response);
            await SaveResourceConversationStateAsync(conversationId, updatedState);

            return new ResourceConversationExchangeResult
            {
                ConversationId = conversationId,
                Message = response.Message,
                State = updatedState
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in ContinueResourceConversationAsync for conversation {ConversationId}", conversationId);
            throw new InvalidOperationException("Failed to continue the text-based conversation.", ex);
        }
    }

    private async Task<string> ResolveNativeLanguageAsync()
    {
        var userProfileRepo = _serviceProvider.GetRequiredService<UserProfileRepository>();
        var userProfile = await userProfileRepo.GetAsync();

        return string.IsNullOrWhiteSpace(userProfile?.NativeLanguage)
            ? "English"
            : userProfile.NativeLanguage;
    }

    private async Task<string> ResolveResourceConversationTargetLanguageAsync(
        LearningResource resource,
        string? explicitTargetLanguage)
    {
        if (!string.IsNullOrWhiteSpace(explicitTargetLanguage))
        {
            return explicitTargetLanguage;
        }

        if (!string.IsNullOrWhiteSpace(resource.Language) &&
            !string.Equals(resource.Language, "Other", StringComparison.OrdinalIgnoreCase))
        {
            return resource.Language;
        }

        return await ResolveTargetLanguageAsync(null);
    }

    private async Task<string> NormalizeResourceTranscriptAsync(LearningResource resource, string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(resource.Transcript))
        {
            return string.Empty;
        }

        var transcriptFormatting = _serviceProvider.GetService<TranscriptFormattingService>();
        return transcriptFormatting is null
            ? resource.Transcript.Trim()
            : transcriptFormatting.NormalizeForSpeech(resource.Transcript, targetLanguage);
    }

    private async Task<ResourceConversationPack> BuildResourceConversationPackAsync(
        LearningResource resource,
        string normalizedTranscript,
        string targetLanguage,
        string nativeLanguage)
    {
        var fallbackPack = BuildFallbackResourceConversationPack(resource, normalizedTranscript, nativeLanguage);
        var existingItems = resource.Vocabulary?
            .Where(item => !string.IsNullOrWhiteSpace(item.TargetLanguageTerm))
            .Take(12)
            .Select(item => new
            {
                term = item.TargetLanguageTerm,
                meaning = item.NativeLanguageTerm,
                kind = InferTeachingPointKind(item.Tags),
                example = item.ExampleSentences?
                    .Select(sentence => sentence.TargetSentence)
                    .FirstOrDefault(sentence => !string.IsNullOrWhiteSpace(sentence))
            })
            .Cast<object>()
            .ToList() ?? new List<object>();

        try
        {
            var prompt = await RenderTemplateAsync(
                "BuildResourceConversationPack.scriban-txt",
                new
                {
                    target_language = targetLanguage,
                    native_language = nativeLanguage,
                    resource_title = resource.Title ?? "Imported text",
                    resource_description = resource.Description ?? string.Empty,
                    resource_language = resource.Language ?? targetLanguage,
                    transcript = normalizedTranscript,
                    has_existing_items = resource.Vocabulary?.Any() == true,
                    existing_items = existingItems
                });

            var aiPackJson = await _aiService.SendPrompt<string>(BuildResourcePackJsonPrompt(prompt));
            var aiPack = ParseResourceConversationPack(aiPackJson);
            return FinalizeResourceConversationPack(aiPack, fallbackPack);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falling back to heuristic lesson pack for resource {ResourceId}", resource.Id);
            return fallbackPack;
        }
    }

    private async Task<string> GenerateResourceOpeningAsync(ResourceConversationState state)
    {
        try
        {
            var prompt = await RenderTemplateAsync(
                "StartConversation.resource.scriban-txt",
                new
                {
                    target_language = state.TargetLanguage,
                    resource_title = state.Pack.ResourceTitle,
                    resource_summary = state.Pack.ResourceSummary,
                    topics = state.Pack.Topics.Take(3).Select(topic => new
                    {
                        label = topic.Label,
                        why_it_matters = topic.WhyItMatters
                    }),
                    first_focus_label = state.CurrentFocusLabel ?? state.Pack.Topics.FirstOrDefault()?.Label ?? "the text"
                });

            var response = await _aiService.SendPrompt<string>(prompt);
            return string.IsNullOrWhiteSpace(response)
                ? BuildFallbackOpening(state)
                : NormalizeReplyMessage(response);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falling back to default opening for resource conversation {ResourceId}", state.ResourceId);
            return BuildFallbackOpening(state);
        }
    }

    private async Task<string> CreateConversationShellAsync(string language)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var conversation = new Conversation
        {
            CreatedAt = DateTime.UtcNow,
            Language = language
        };

        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        _syncService?.TriggerSyncAsync().ConfigureAwait(false);
        return conversation.Id;
    }

    private async Task<ResourceConversationState?> LoadResourceConversationStateAsync(string conversationId)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var memoryState = await db.ConversationMemoryStates
            .AsNoTracking()
            .FirstOrDefaultAsync(state => state.ConversationId == conversationId);

        if (memoryState is null || string.IsNullOrWhiteSpace(memoryState.SerializedState))
        {
            return null;
        }

        return JsonSerializer.Deserialize<ResourceConversationState>(
            memoryState.SerializedState,
            ResourceConversationJsonOptions);
    }

    private async Task SaveResourceConversationStateAsync(string conversationId, ResourceConversationState state)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var serializedState = JsonSerializer.Serialize(state, ResourceConversationJsonOptions);
        var discussedVocabulary = string.Join(
            ", ",
            state.CompletedTeachingPointIds
                .Select(id => state.Pack.TeachingPoints.FirstOrDefault(point => point.Id == id)?.Item)
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Take(12));

        var existing = await db.ConversationMemoryStates
            .FirstOrDefaultAsync(memory => memory.ConversationId == conversationId);

        if (existing is null)
        {
            db.ConversationMemoryStates.Add(new ConversationMemoryState
            {
                ConversationId = conversationId,
                SerializedState = serializedState,
                ConversationSummary = state.Pack.ResourceSummary,
                DiscussedVocabulary = string.IsNullOrWhiteSpace(discussedVocabulary) ? null : discussedVocabulary,
                DetectedProficiencyLevel = $"{state.Difficulty}:{state.LearnerSignal}",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        }
        else
        {
            existing.SerializedState = serializedState;
            existing.ConversationSummary = state.Pack.ResourceSummary;
            existing.DiscussedVocabulary = string.IsNullOrWhiteSpace(discussedVocabulary) ? null : discussedVocabulary;
            existing.DetectedProficiencyLevel = $"{state.Difficulty}:{state.LearnerSignal}";
            existing.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
        _syncService?.TriggerSyncAsync().ConfigureAwait(false);
    }

    private ResourceConversationState CreateInitialResourceConversationState(
        LearningResource resource,
        string targetLanguage,
        ResourceConversationPack pack)
    {
        var firstTeachingPoint = pack.TeachingPoints.FirstOrDefault();
        var suggestedReplies = targetLanguage.Equals("English", StringComparison.OrdinalIgnoreCase)
            ? new List<string>
            {
                "I think the text is about...",
                "One useful phrase is...",
                "The speaker seems to mean..."
            }
            : new List<string>();

        return new ResourceConversationState
        {
            ResourceId = resource.Id,
            TargetLanguage = targetLanguage,
            Pack = pack,
            CurrentMode = "warm_up",
            Difficulty = "steady",
            LearnerSignal = "new_session",
            CurrentFocusId = firstTeachingPoint?.Id ?? pack.Topics.FirstOrDefault()?.Id,
            CurrentFocusLabel = firstTeachingPoint?.Item ?? pack.Topics.FirstOrDefault()?.Label ?? pack.ResourceTitle,
            TeacherNote = "Start with a low-pressure prompt tied to the text before teaching or checking details.",
            SuggestedReplies = suggestedReplies,
            TurnCount = 0
        };
    }

    private static ResourceConversationPack FinalizeResourceConversationPack(
        ResourceConversationPack? aiPack,
        ResourceConversationPack fallbackPack)
    {
        var pack = aiPack ?? new ResourceConversationPack();

        var normalizedTopics = NormalizeTopics(pack.Topics);
        var normalizedTeachingPoints = NormalizeTeachingPoints(pack.TeachingPoints);
        var normalizedChecks = NormalizeComprehensionChecks(pack.ComprehensionChecks);
        var normalizedTransfers = NormalizeTransferPrompts(pack.TransferPrompts);

        return new ResourceConversationPack
        {
            ResourceTitle = string.IsNullOrWhiteSpace(pack.ResourceTitle)
                ? fallbackPack.ResourceTitle
                : pack.ResourceTitle.Trim(),
            ResourceSummary = string.IsNullOrWhiteSpace(pack.ResourceSummary)
                ? fallbackPack.ResourceSummary
                : pack.ResourceSummary.Trim(),
            Topics = normalizedTopics.Count > 0 ? normalizedTopics : fallbackPack.Topics,
            TeachingPoints = normalizedTeachingPoints.Count > 0 ? normalizedTeachingPoints : fallbackPack.TeachingPoints,
            ComprehensionChecks = normalizedChecks.Count > 0 ? normalizedChecks : fallbackPack.ComprehensionChecks,
            TransferPrompts = normalizedTransfers.Count > 0 ? normalizedTransfers : fallbackPack.TransferPrompts
        };
    }

    private static List<ResourceConversationTopic> NormalizeTopics(IEnumerable<ResourceConversationTopic>? topics)
    {
        return topics?
            .Where(topic => !string.IsNullOrWhiteSpace(topic.Label))
            .Select((topic, index) => new ResourceConversationTopic
            {
                Id = string.IsNullOrWhiteSpace(topic.Id)
                    ? BuildStableId(topic.Label, "topic", index + 1)
                    : BuildStableId(topic.Id, "topic", index + 1),
                Label = topic.Label.Trim(),
                WhyItMatters = string.IsNullOrWhiteSpace(topic.WhyItMatters)
                    ? "Useful for understanding and discussing the text."
                    : topic.WhyItMatters.Trim()
            })
            .DistinctBy(topic => topic.Id)
            .Take(MaxResourceTopicsToPrompt)
            .ToList()
            ?? new List<ResourceConversationTopic>();
    }

    private static List<ResourceConversationTeachingPoint> NormalizeTeachingPoints(IEnumerable<ResourceConversationTeachingPoint>? points)
    {
        return points?
            .Where(point => !string.IsNullOrWhiteSpace(point.Item))
            .Select((point, index) => new ResourceConversationTeachingPoint
            {
                Id = string.IsNullOrWhiteSpace(point.Id)
                    ? BuildStableId(point.Item, "teach", index + 1)
                    : BuildStableId(point.Id, "teach", index + 1),
                Item = point.Item.Trim(),
                Meaning = string.IsNullOrWhiteSpace(point.Meaning) ? "Useful expression from the text." : point.Meaning.Trim(),
                Kind = string.IsNullOrWhiteSpace(point.Kind) ? "expression" : point.Kind.Trim(),
                Example = point.Example?.Trim() ?? string.Empty,
                Difficulty = string.IsNullOrWhiteSpace(point.Difficulty) ? "core" : point.Difficulty.Trim()
            })
            .DistinctBy(point => point.Id)
            .Take(12)
            .ToList()
            ?? new List<ResourceConversationTeachingPoint>();
    }

    private static List<ResourceConversationComprehensionCheck> NormalizeComprehensionChecks(IEnumerable<ResourceConversationComprehensionCheck>? checks)
    {
        return checks?
            .Where(check => !string.IsNullOrWhiteSpace(check.Prompt))
            .Select((check, index) => new ResourceConversationComprehensionCheck
            {
                Id = string.IsNullOrWhiteSpace(check.Id)
                    ? BuildStableId(check.Prompt, "check", index + 1)
                    : BuildStableId(check.Id, "check", index + 1),
                Prompt = check.Prompt.Trim(),
                ExpectedIdea = string.IsNullOrWhiteSpace(check.ExpectedIdea)
                    ? "The learner should show understanding of the text."
                    : check.ExpectedIdea.Trim()
            })
            .DistinctBy(check => check.Id)
            .Take(MaxResourceChecksToPrompt)
            .ToList()
            ?? new List<ResourceConversationComprehensionCheck>();
    }

    private static List<ResourceConversationTransferPrompt> NormalizeTransferPrompts(IEnumerable<ResourceConversationTransferPrompt>? prompts)
    {
        return prompts?
            .Where(prompt => !string.IsNullOrWhiteSpace(prompt.Prompt))
            .Select((prompt, index) => new ResourceConversationTransferPrompt
            {
                Id = string.IsNullOrWhiteSpace(prompt.Id)
                    ? BuildStableId(prompt.Prompt, "transfer", index + 1)
                    : BuildStableId(prompt.Id, "transfer", index + 1),
                Scenario = string.IsNullOrWhiteSpace(prompt.Scenario) ? "Real life" : prompt.Scenario.Trim(),
                WhyItFits = string.IsNullOrWhiteSpace(prompt.WhyItFits)
                    ? "Connect the text to the learner's real life."
                    : prompt.WhyItFits.Trim(),
                Prompt = prompt.Prompt.Trim()
            })
            .DistinctBy(prompt => prompt.Id)
            .Take(MaxResourceTransfersToPrompt)
            .ToList()
            ?? new List<ResourceConversationTransferPrompt>();
    }

    private ResourceConversationPack BuildFallbackResourceConversationPack(
        LearningResource resource,
        string normalizedTranscript,
        string nativeLanguage)
    {
        var sentences = SplitTranscriptIntoSentences(normalizedTranscript);
        var summarySentences = sentences.Take(2).ToList();
        var summary = summarySentences.Count switch
        {
            0 => $"This text is about {resource.Title ?? "the topic of the resource"}.",
            1 => summarySentences[0],
            _ => $"{summarySentences[0]} {summarySentences[1]}"
        };

        var teachingPoints = resource.Vocabulary?
            .Where(word => !string.IsNullOrWhiteSpace(word.TargetLanguageTerm))
            .Take(8)
            .Select((word, index) => new ResourceConversationTeachingPoint
            {
                Id = BuildStableId(word.TargetLanguageTerm!, "teach", index + 1),
                Item = word.TargetLanguageTerm!,
                Meaning = word.NativeLanguageTerm ?? "Useful item from the text.",
                Kind = InferTeachingPointKind(word.Tags),
                Example = word.ExampleSentences?
                    .Select(sentence => sentence.TargetSentence)
                    .FirstOrDefault(sentence => !string.IsNullOrWhiteSpace(sentence))
                    ?? sentences.FirstOrDefault(sentence =>
                        sentence.Contains(word.TargetLanguageTerm!, StringComparison.OrdinalIgnoreCase))
                    ?? string.Empty,
                Difficulty = "core"
            })
            .ToList()
            ?? new List<ResourceConversationTeachingPoint>();

        if (teachingPoints.Count < 4)
        {
            teachingPoints.AddRange(
                sentences
                    .Where(sentence => sentence.Length <= 120)
                    .Take(4 - teachingPoints.Count)
                    .Select((sentence, index) => new ResourceConversationTeachingPoint
                    {
                        Id = BuildStableId(sentence, "sentence", index + 1),
                        Item = sentence,
                        Meaning = $"Useful line from the text in {nativeLanguage}.",
                        Kind = "sentence",
                        Example = sentence,
                        Difficulty = "core"
                    }));
        }

        return new ResourceConversationPack
        {
            ResourceTitle = string.IsNullOrWhiteSpace(resource.Title) ? "Imported text" : resource.Title.Trim(),
            ResourceSummary = summary,
            Topics =
            [
                new()
                {
                    Id = "main-idea",
                    Label = string.IsNullOrWhiteSpace(resource.Title) ? "Main idea" : resource.Title.Trim(),
                    WhyItMatters = "Anchor the conversation to what the text is mainly about."
                },
                new()
                {
                    Id = "useful-language",
                    Label = "Useful language",
                    WhyItMatters = "Practice high-value expressions from the text in conversation."
                },
                new()
                {
                    Id = "real-life-link",
                    Label = "Real-life link",
                    WhyItMatters = "Move from understanding the text to talking about real experience."
                }
            ],
            TeachingPoints = teachingPoints.Take(12).ToList(),
            ComprehensionChecks =
            [
                new()
                {
                    Id = "check-main-idea",
                    Prompt = "What is the main idea of the text?",
                    ExpectedIdea = "The learner should explain the main point in simple language."
                },
                new()
                {
                    Id = "check-detail",
                    Prompt = "Which detail from the text stood out to you?",
                    ExpectedIdea = "The learner should mention a clear detail from the text."
                },
                new()
                {
                    Id = "check-meaning",
                    Prompt = "What do you think the speaker or writer really means here?",
                    ExpectedIdea = "The learner should show they understood the intention or meaning."
                }
            ],
            TransferPrompts =
            [
                new()
                {
                    Id = "transfer-personal",
                    Scenario = "Personal experience",
                    WhyItFits = "Connect the text to the learner's own life.",
                    Prompt = "Have you had a similar experience in real life?"
                },
                new()
                {
                    Id = "transfer-opinion",
                    Scenario = "Opinion",
                    WhyItFits = "Turn understanding into a personal response.",
                    Prompt = "Do you agree with the idea in the text? Why or why not?"
                },
                new()
                {
                    Id = "transfer-useful-phrase",
                    Scenario = "Using a phrase",
                    WhyItFits = "Practice a useful expression from the text in a fresh context.",
                    Prompt = "How could you use one expression from the text in your own conversation?"
                }
            ]
        };
    }

    private static ResourceConversationState ApplyTurnResponse(
        ResourceConversationState currentState,
        ResourceConversationTurnResponse response)
    {
        var nextState = new ResourceConversationState
        {
            ResourceId = currentState.ResourceId,
            TargetLanguage = currentState.TargetLanguage,
            Pack = currentState.Pack,
            CurrentMode = NormalizeMode(response.CurrentMode, currentState.CurrentMode),
            Difficulty = NormalizeDifficulty(response.Difficulty, currentState.Difficulty),
            LearnerSignal = NormalizeSignal(response.LearnerSignal, currentState.LearnerSignal),
            CurrentFocusId = currentState.CurrentFocusId,
            CurrentFocusLabel = currentState.CurrentFocusLabel,
            TeacherNote = string.IsNullOrWhiteSpace(response.TeacherNote)
                ? currentState.TeacherNote
                : response.TeacherNote.Trim(),
            SuggestedReplies = NormalizeSuggestedReplies(response.SuggestedReplies, currentState.TargetLanguage),
            CompletedTeachingPointIds = MergeKnownIds(
                currentState.CompletedTeachingPointIds,
                response.CompletedTeachingPointIds,
                currentState.Pack.TeachingPoints.Select(point => point.Id)),
            CompletedCheckPointIds = MergeKnownIds(
                currentState.CompletedCheckPointIds,
                response.CompletedCheckPointIds,
                currentState.Pack.ComprehensionChecks.Select(check => check.Id)),
            CoveredTopicIds = MergeKnownIds(
                currentState.CoveredTopicIds,
                response.CoveredTopicIds,
                currentState.Pack.Topics.Select(topic => topic.Id)),
            TurnCount = currentState.TurnCount + 1
        };

        var requestedFocusId = ResolveKnownFocusId(response.CurrentFocusId, currentState.Pack);
        if (!string.IsNullOrWhiteSpace(requestedFocusId))
        {
            nextState.CurrentFocusId = requestedFocusId;
            nextState.CurrentFocusLabel = ResolveFocusLabel(requestedFocusId, currentState.Pack);
        }
        else if (!string.IsNullOrWhiteSpace(response.CurrentFocusLabel))
        {
            nextState.CurrentFocusLabel = response.CurrentFocusLabel.Trim();
        }

        if (string.IsNullOrWhiteSpace(nextState.CurrentFocusLabel))
        {
            nextState.CurrentFocusId = RecommendNextFocusId(nextState);
            nextState.CurrentFocusLabel = ResolveFocusLabel(nextState.CurrentFocusId, currentState.Pack);
        }

        return nextState;
    }

    private static ResourcePromptContext BuildPromptContext(List<ConversationChunk> chunks)
    {
        var usableChunks = chunks
            .Where(chunk => !string.IsNullOrWhiteSpace(chunk.Text))
            .ToList();

        var recentChunks = usableChunks
            .TakeLast(8)
            .ToList();

        if (usableChunks.Count <= recentChunks.Count)
        {
            return new ResourcePromptContext
            {
                RecentChunks = recentChunks,
                HasSummary = false,
                ConversationSummary = string.Empty
            };
        }

        var earlierSummary = string.Join(
            " ",
            usableChunks
                .Take(usableChunks.Count - recentChunks.Count)
                .TakeLast(6)
                .Select(chunk => $"{chunk.Author}: {TrimSummarySnippet(chunk.Text, 120)}"));

        return new ResourcePromptContext
        {
            RecentChunks = recentChunks,
            HasSummary = !string.IsNullOrWhiteSpace(earlierSummary),
            ConversationSummary = earlierSummary
        };
    }

    private static string NormalizeReplyMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        var normalized = message
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

        while (normalized.Contains("  ", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("  ", " ", StringComparison.Ordinal);
        }

        return normalized.Trim('"');
    }

    private static ResourceConversationPack ParseResourceConversationPack(string? responseText)
    {
        var json = ExtractJsonObject(responseText ?? string.Empty);
        var pack = JsonSerializer.Deserialize<ResourceConversationPack>(json, ResourceConversationJsonOptions);
        return pack ?? new ResourceConversationPack();
    }

    private static ResourceConversationTurnResponse ParseResourceConversationTurnResponse(string? responseText)
    {
        var json = ExtractJsonObject(responseText ?? string.Empty);
        var response = JsonSerializer.Deserialize<ResourceConversationTurnResponse>(json, ResourceConversationJsonOptions);
        return response ?? new ResourceConversationTurnResponse();
    }

    private static string TrimSummarySnippet(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var normalized = NormalizeReplyMessage(text);
        return normalized.Length <= maxChars
            ? normalized
            : normalized[..maxChars] + "...";
    }

    private async Task<string> RenderTemplateAsync(string templateName, object model)
    {
        using Stream templateStream = await _fileSystem.OpenAppPackageFileAsync(templateName);
        using var reader = new StreamReader(templateStream);
        var template = Template.Parse(await reader.ReadToEndAsync());
        return await template.RenderAsync(model);
    }

    private static string BuildFallbackOpening(ResourceConversationState state)
    {
        var topic = state.Pack.Topics.FirstOrDefault()?.Label ?? "the text";
        return $"Let's talk about \"{state.Pack.ResourceTitle}\". It is about {topic.ToLowerInvariant()}. What part stood out to you first?";
    }

    private static string BuildFallbackResourceReply(ResourceConversationState state)
    {
        var focusLabel = state.CurrentFocusLabel ?? state.Pack.TeachingPoints.FirstOrDefault()?.Item ?? "the text";
        return $"Let's stay with {focusLabel}. Tell me a little more in your own words.";
    }

    private static string BuildResourcePackJsonPrompt(string prompt)
    {
        return $"{prompt}\n\n" +
               "Return exactly one JSON object with no markdown and no code fences.\n" +
               "Use this shape exactly:\n" +
               "{\n" +
               "  \"ResourceTitle\": \"string\",\n" +
               "  \"ResourceSummary\": \"string\",\n" +
               "  \"Topics\": [\n" +
               "    { \"Id\": \"string\", \"Label\": \"string\", \"WhyItMatters\": \"string\" }\n" +
               "  ],\n" +
               "  \"TeachingPoints\": [\n" +
               "    { \"Id\": \"string\", \"Item\": \"string\", \"Meaning\": \"string\", \"Kind\": \"string\", \"Example\": \"string\", \"Difficulty\": \"string\" }\n" +
               "  ],\n" +
               "  \"ComprehensionChecks\": [\n" +
               "    { \"Id\": \"string\", \"Prompt\": \"string\", \"ExpectedIdea\": \"string\" }\n" +
               "  ],\n" +
               "  \"TransferPrompts\": [\n" +
               "    { \"Id\": \"string\", \"Scenario\": \"string\", \"WhyItFits\": \"string\", \"Prompt\": \"string\" }\n" +
               "  ]\n" +
               "}\n" +
               "Use empty arrays instead of nulls.";
    }

    private static string BuildResourceTurnJsonPrompt(string prompt)
    {
        return $"{prompt}\n\n" +
               "Return exactly one JSON object with no markdown and no code fences.\n" +
               "Use this shape exactly:\n" +
               "{\n" +
               "  \"Message\": \"string\",\n" +
               "  \"CurrentMode\": \"teach|check_understanding|transfer_to_real_life|clarify|recycle|simplify|deepen\",\n" +
               "  \"Difficulty\": \"easier|steady|harder\",\n" +
               "  \"LearnerSignal\": \"string\",\n" +
               "  \"CurrentFocusId\": \"string or null\",\n" +
               "  \"CurrentFocusLabel\": \"string or null\",\n" +
               "  \"TeacherNote\": \"string or null\",\n" +
               "  \"SuggestedReplies\": [\"string\"],\n" +
               "  \"CompletedTeachingPointIds\": [\"string\"],\n" +
               "  \"CompletedCheckPointIds\": [\"string\"],\n" +
               "  \"CoveredTopicIds\": [\"string\"]\n" +
               "}\n" +
               "Use empty arrays instead of nulls.";
    }

    private static List<string> SplitTranscriptIntoSentences(string transcript)
    {
        return transcript
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Split(['\n', '.', '!', '?'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(sentence => sentence.Trim())
            .Where(sentence => sentence.Length > 3)
            .Take(12)
            .ToList();
    }

    private static string InferTeachingPointKind(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags))
        {
            return "expression";
        }

        var lowered = tags.ToLowerInvariant();
        if (lowered.Contains("sentence"))
        {
            return "sentence";
        }

        if (lowered.Contains("phrase"))
        {
            return "phrase";
        }

        if (lowered.Contains("expression"))
        {
            return "expression";
        }

        return lowered.Contains("verb") || lowered.Contains("noun") || lowered.Contains("adjective")
            ? lowered
            : "expression";
    }

    private static string BuildStableId(string source, string prefix, int index)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return $"{prefix}-{index}";
        }

        var builder = new StringBuilder();
        foreach (var character in source.Trim().ToLowerInvariant())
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
            ? $"{prefix}-{index}"
            : normalized;
    }

    private static string NormalizeMode(string? candidate, string fallback)
    {
        var normalized = candidate?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "warm_up" => "warm_up",
            "teach" => "teach",
            "check_understanding" => "check_understanding",
            "transfer_to_real_life" => "transfer_to_real_life",
            "clarify" => "clarify",
            "recycle" => "recycle",
            "simplify" => "simplify",
            "deepen" => "deepen",
            _ => fallback
        };
    }

    private static string NormalizeDifficulty(string? candidate, string fallback)
    {
        var normalized = candidate?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "easier" => "easier",
            "steady" => "steady",
            "harder" => "harder",
            _ => fallback
        };
    }

    private static string NormalizeSignal(string? candidate, string fallback)
    {
        return string.IsNullOrWhiteSpace(candidate)
            ? fallback
            : candidate.Trim().ToLowerInvariant();
    }

    private static List<string> NormalizeSuggestedReplies(IEnumerable<string>? replies, string targetLanguage)
    {
        var normalized = replies?
            .Where(reply => !string.IsNullOrWhiteSpace(reply))
            .Select(reply => reply.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToList()
            ?? new List<string>();

        if (normalized.Count > 0)
        {
            return normalized;
        }

        return targetLanguage.Equals("English", StringComparison.OrdinalIgnoreCase)
            ? new List<string>
            {
                "I think it means...",
                "A useful phrase is...",
                "In real life, I would say..."
            }
            : new List<string>();
    }

    private static List<string> MergeKnownIds(
        IEnumerable<string> existingIds,
        IEnumerable<string>? newIds,
        IEnumerable<string> knownIds)
    {
        var known = new HashSet<string>(knownIds, StringComparer.OrdinalIgnoreCase);
        return existingIds
            .Concat(newIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id) && known.Contains(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? ResolveKnownFocusId(string? candidate, ResourceConversationPack pack)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var knownIds = pack.Topics.Select(topic => topic.Id)
            .Concat(pack.TeachingPoints.Select(point => point.Id))
            .Concat(pack.ComprehensionChecks.Select(check => check.Id))
            .Concat(pack.TransferPrompts.Select(prompt => prompt.Id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return knownIds.Contains(candidate) ? candidate : null;
    }

    private static string? ResolveFocusLabel(string? focusId, ResourceConversationPack pack)
    {
        if (string.IsNullOrWhiteSpace(focusId))
        {
            return null;
        }

        return pack.TeachingPoints.FirstOrDefault(point => point.Id == focusId)?.Item
            ?? pack.Topics.FirstOrDefault(topic => topic.Id == focusId)?.Label
            ?? pack.ComprehensionChecks.FirstOrDefault(check => check.Id == focusId)?.Prompt
            ?? pack.TransferPrompts.FirstOrDefault(prompt => prompt.Id == focusId)?.Scenario;
    }

    private static string? RecommendNextFocusId(ResourceConversationState state)
    {
        if (state.CurrentMode == "check_understanding")
        {
            return state.Pack.ComprehensionChecks
                .Select(check => check.Id)
                .FirstOrDefault(id => !state.CompletedCheckPointIds.Contains(id, StringComparer.OrdinalIgnoreCase));
        }

        if (state.CurrentMode == "transfer_to_real_life" || state.CurrentMode == "deepen")
        {
            return state.Pack.TransferPrompts
                .Select(prompt => prompt.Id)
                .FirstOrDefault()
                ?? state.Pack.Topics
                    .Select(topic => topic.Id)
                    .FirstOrDefault(id => !state.CoveredTopicIds.Contains(id, StringComparer.OrdinalIgnoreCase));
        }

        return state.Pack.TeachingPoints
            .Select(point => point.Id)
            .FirstOrDefault(id => !state.CompletedTeachingPointIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            ?? state.Pack.Topics
                .Select(topic => topic.Id)
                .FirstOrDefault(id => !state.CoveredTopicIds.Contains(id, StringComparer.OrdinalIgnoreCase));
    }

    private sealed class ResourcePromptContext
    {
        public List<ConversationChunk> RecentChunks { get; init; } = [];
        public bool HasSummary { get; init; }
        public string ConversationSummary { get; init; } = string.Empty;
    }
}
