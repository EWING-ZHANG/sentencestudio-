using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Scriban;
using System.Text.Json;
using SentenceStudio.Abstractions;
using SentenceStudio.Data;
using SentenceStudio.Shared.Models;

namespace SentenceStudio.Services;

public partial class ConversationService
{
    private const string DefaultPersonaName = "Alex";
    private const string DefaultTargetLanguage = "English";

    private readonly IServiceProvider _serviceProvider;
    private readonly AiService _aiService;
    private readonly ISyncService? _syncService;
    private readonly IFileSystemService _fileSystem;
    private readonly ILogger<ConversationService> _logger;

    public ConversationService(IServiceProvider serviceProvider, ILogger<ConversationService> logger)
    {
        _serviceProvider = serviceProvider;
        _aiService = serviceProvider.GetRequiredService<AiService>();
        _syncService = serviceProvider.GetService<ISyncService>();
        _fileSystem = serviceProvider.GetRequiredService<IFileSystemService>();
        _logger = logger;
    }

    private async Task<string> GetSystemPromptAsync(string targetLanguage, string personaName = DefaultPersonaName)
    {
        using Stream templateStream = await _fileSystem.OpenAppPackageFileAsync("Conversation.system.scriban-txt");
        using var reader = new StreamReader(templateStream);
        var template = Template.Parse(await reader.ReadToEndAsync());
        return await template.RenderAsync(new
        {
            name = personaName,
            target_language = targetLanguage
        });
    }

    private async Task<string> GetScenarioSystemPromptAsync(ConversationScenario scenario, string? targetLanguage = null)
    {
        targetLanguage = await ResolveTargetLanguageAsync(targetLanguage);

        using Stream templateStream = await _fileSystem.OpenAppPackageFileAsync("Conversation.scenario.scriban-txt");
        using var reader = new StreamReader(templateStream);
        var template = Template.Parse(await reader.ReadToEndAsync());

        return await template.RenderAsync(new
        {
            scenario = new
            {
                persona_name = scenario.PersonaName,
                persona_description = scenario.PersonaDescription,
                situation_description = scenario.SituationDescription,
                conversation_type = scenario.ConversationType.ToString(),
                question_bank = scenario.QuestionBank
            },
            target_language = targetLanguage
        });
    }

    public async Task<Conversation?> ResumeConversation()
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Conversations
            .Include(c => c.Chunks)
            .OrderByDescending(c => c.Id)
            .FirstOrDefaultAsync();
    }

    public async Task SaveConversationChunk(ConversationChunk chunk)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        if (chunk.CreatedAt == default)
        {
            chunk.CreatedAt = DateTime.UtcNow;
        }

        try
        {
            if (!string.IsNullOrEmpty(chunk.Id))
            {
                db.ConversationChunks.Update(chunk);
            }
            else
            {
                db.ConversationChunks.Add(chunk);
            }

            await db.SaveChangesAsync();
            _syncService?.TriggerSyncAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in SaveConversationChunk");
        }
    }

    public async Task<string> StartConversation(ConversationScenario? scenario = null, string? targetLanguage = null)
    {
        try
        {
            targetLanguage = await ResolveTargetLanguageAsync(targetLanguage);

            string systemPrompt;
            string userPrompt;

            if (scenario is not null)
            {
                systemPrompt = await GetScenarioSystemPromptAsync(scenario, targetLanguage);
                _logger.LogInformation(
                    "Starting conversation with scenario {ScenarioName} in {TargetLanguage}",
                    scenario.Name,
                    targetLanguage);

                using Stream scenarioTemplateStream = await _fileSystem.OpenAppPackageFileAsync("StartConversation.scenario.scriban-txt");
                using var scenarioReader = new StreamReader(scenarioTemplateStream);
                var scenarioTemplate = Template.Parse(await scenarioReader.ReadToEndAsync());
                userPrompt = await scenarioTemplate.RenderAsync(new
                {
                    scenario = new
                    {
                        persona_name = scenario.PersonaName,
                        persona_description = scenario.PersonaDescription,
                        situation_description = scenario.SituationDescription,
                        conversation_type = scenario.ConversationType.ToString()
                    },
                    target_language = targetLanguage
                });
            }
            else
            {
                systemPrompt = await GetSystemPromptAsync(targetLanguage);

                using Stream templateStream = await _fileSystem.OpenAppPackageFileAsync("StartConversation.scriban-txt");
                using var reader = new StreamReader(templateStream);
                var template = Template.Parse(await reader.ReadToEndAsync());
                userPrompt = await template.RenderAsync(new { target_language = targetLanguage });
            }

            var combinedPrompt = $"SYSTEM INSTRUCTIONS:\n{systemPrompt}\n\nTASK:\n{userPrompt}";
            var response = await _aiService.SendPrompt<string>(combinedPrompt);

            return string.IsNullOrWhiteSpace(response)
                ? throw new InvalidOperationException("The AI service returned an empty opening message.")
                : response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in StartConversation");
            throw new InvalidOperationException("Failed to start the conversation.", ex);
        }
    }

    public async Task<Reply> ContinueConversation(
        List<ConversationChunk> chunks,
        ConversationScenario? scenario = null,
        string? targetLanguage = null)
    {
        try
        {
            targetLanguage = await ResolveTargetLanguageAsync(targetLanguage);

            string prompt;

            if (scenario is not null)
            {
                using Stream templateStream = await _fileSystem.OpenAppPackageFileAsync("ContinueConversation.scenario.scriban-txt");
                using var reader = new StreamReader(templateStream);
                var template = Template.Parse(await reader.ReadToEndAsync());
                prompt = await template.RenderAsync(new
                {
                    scenario = new
                    {
                        persona_name = scenario.PersonaName,
                        persona_description = scenario.PersonaDescription,
                        situation_description = scenario.SituationDescription,
                        conversation_type = scenario.ConversationType.ToString()
                    },
                    chunks,
                    target_language = targetLanguage
                });
            }
            else
            {
                using Stream templateStream = await _fileSystem.OpenAppPackageFileAsync("ContinueConversation.scriban-txt");
                using var reader = new StreamReader(templateStream);
                var template = Template.Parse(await reader.ReadToEndAsync());
                prompt = await template.RenderAsync(new
                {
                    name = DefaultPersonaName,
                    chunks,
                    target_language = targetLanguage
                });
            }

            var responseJson = await _aiService.SendPrompt<string>(BuildReplyJsonPrompt(prompt));
            var response = ParseReply(responseJson);
            if (response is null || string.IsNullOrWhiteSpace(response.Message))
            {
                throw new InvalidOperationException("The AI service returned an empty conversation reply.");
            }

            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in ContinueConversation");
            throw new InvalidOperationException("Failed to continue the conversation.", ex);
        }
    }

    public async Task<string> SaveConversation(Conversation conversation)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        if (conversation.CreatedAt == default)
        {
            conversation.CreatedAt = DateTime.UtcNow;
        }

        try
        {
            if (!string.IsNullOrEmpty(conversation.Id))
            {
                db.Conversations.Update(conversation);
            }
            else
            {
                db.Conversations.Add(conversation);
            }

            await db.SaveChangesAsync();
            _syncService?.TriggerSyncAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in SaveConversation");
        }

        return conversation.Id;
    }

    public async Task DeleteConversation(Conversation conversation)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        try
        {
            db.Conversations.Remove(conversation);
            await db.SaveChangesAsync();
            _syncService?.TriggerSyncAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in DeleteConversation");
        }
    }

    public async Task<List<Conversation>> GetAllConversationsAsync()
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Conversations
            .Include(c => c.Chunks)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync();
    }

    public async Task<Conversation?> GetConversationAsync(string id)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.Conversations
            .Include(c => c.Chunks)
            .FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task<List<ConversationChunk>> GetConversationChunksAsync(string conversationId)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.ConversationChunks
            .Where(cc => cc.ConversationId == conversationId)
            .OrderBy(cc => cc.CreatedAt)
            .ToListAsync();
    }

    private async Task<string> ResolveTargetLanguageAsync(string? targetLanguage)
    {
        if (!string.IsNullOrWhiteSpace(targetLanguage))
        {
            return targetLanguage;
        }

        var userProfileRepo = _serviceProvider.GetRequiredService<UserProfileRepository>();
        var userProfile = await userProfileRepo.GetAsync();
        return string.IsNullOrWhiteSpace(userProfile?.TargetLanguage)
            ? DefaultTargetLanguage
            : userProfile.TargetLanguage;
    }

    private static string BuildReplyJsonPrompt(string prompt)
    {
        return $"{prompt}\n\n" +
               "Return exactly one JSON object with no markdown and no code fences.\n" +
               "Use this shape exactly:\n" +
               "{\n" +
               "  \"message\": \"string\",\n" +
               "  \"comprehension_score\": 0,\n" +
               "  \"comprehension_notes\": \"string\",\n" +
               "  \"grammar_corrections\": [\n" +
               "    {\n" +
               "      \"original\": \"string\",\n" +
               "      \"corrected\": \"string\",\n" +
               "      \"explanation\": \"string\"\n" +
               "    }\n" +
               "  ]\n" +
               "}\n" +
               "If there are no grammar corrections, return an empty array.";
    }

    private static Reply ParseReply(string? responseJson)
    {
        if (string.IsNullOrWhiteSpace(responseJson))
        {
            throw new InvalidOperationException("The AI service returned an empty response body.");
        }

        var json = ExtractJsonObject(responseJson);
        var reply = JsonSerializer.Deserialize<Reply>(
            json,
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

        if (reply is null)
        {
            throw new InvalidOperationException("The AI service returned an unreadable conversation reply.");
        }

        reply.GrammarCorrections ??= [];
        return reply;
    }

    private static string ExtractJsonObject(string responseText)
    {
        var trimmed = responseText.Trim();
        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');

        if (start < 0 || end <= start)
        {
            throw new InvalidOperationException("The AI service did not return a JSON object.");
        }

        return trimmed.Substring(start, end - start + 1);
    }
}
