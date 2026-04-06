using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace SentenceStudio.Data;

public class SkillProfileRepository
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ISyncService? _syncService;
    private readonly ILogger<SkillProfileRepository> _logger;
    private readonly SentenceStudio.Abstractions.IPreferencesService? _preferences;

    public SkillProfileRepository(IServiceProvider serviceProvider, ILogger<SkillProfileRepository> logger, ISyncService? syncService = null)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _syncService = syncService;
        _preferences = serviceProvider.GetService<SentenceStudio.Abstractions.IPreferencesService>();
    }

    private string ActiveUserId => _preferences?.Get("active_profile_id", string.Empty) ?? string.Empty;

    public async Task<List<SkillProfile>> ListAsync()
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userId = ActiveUserId;
        if (!string.IsNullOrEmpty(userId))
            return await db.SkillProfiles.Where(s => s.UserProfileId == userId).ToListAsync();
        return await db.SkillProfiles.ToListAsync();
    }

    public async Task<List<SkillProfile>> GetSkillsByLanguageAsync(string language)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userId = ActiveUserId;
        var query = db.SkillProfiles.Where(s => s.Language == language);
        if (!string.IsNullOrEmpty(userId))
            query = query.Where(s => s.UserProfileId == userId);
        return await query.ToListAsync();
    }

    public async Task<string> SaveAsync(SkillProfile item)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        try
        {
            if (item.CreatedAt == default)
                item.CreatedAt = DateTime.UtcNow;

            item.UpdatedAt = DateTime.UtcNow;

            if (string.IsNullOrWhiteSpace(item.Language))
                item.Language = "English";

            if (string.IsNullOrEmpty(item.UserProfileId))
                item.UserProfileId = !string.IsNullOrEmpty(ActiveUserId) ? ActiveUserId : null;

            var exists = !string.IsNullOrEmpty(item.Id)
                && await db.SkillProfiles.AnyAsync(p => p.Id == item.Id);

            if (exists)
            {
                db.SkillProfiles.Update(item);
            }
            else
            {
                db.SkillProfiles.Add(item);
            }

            await db.SaveChangesAsync();

            _syncService?.TriggerSyncAsync().ConfigureAwait(false);

            return item.Id;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in SaveAsync");
            return string.Empty;
        }
    }

    public async Task<int> EnsureStarterProfilesAsync(string? language = null)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        try
        {
            var starterLanguage = await ResolveStarterLanguageAsync(db, language);
            var userId = ActiveUserId;
            var query = db.SkillProfiles.Where(s => s.Language == starterLanguage);
            if (!string.IsNullOrEmpty(userId))
                query = query.Where(s => s.UserProfileId == userId);

            var existingTitles = new HashSet<string>(
                await query
                    .Select(s => s.Title ?? string.Empty)
                    .ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            var now = DateTime.UtcNow;
            var created = 0;

            foreach (var profile in BuildStarterProfiles(starterLanguage))
            {
                var title = profile.Title ?? string.Empty;
                if (existingTitles.Contains(title))
                    continue;

                profile.Language = starterLanguage;
                profile.UserProfileId = !string.IsNullOrEmpty(userId) ? userId : null;
                profile.CreatedAt = now;
                profile.UpdatedAt = now;

                db.SkillProfiles.Add(profile);
                existingTitles.Add(title);
                created++;
            }

            if (created == 0)
                return 0;

            await db.SaveChangesAsync();
            _syncService?.TriggerSyncAsync().ConfigureAwait(false);
            return created;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to ensure starter skill profiles");
            return 0;
        }
    }

    public async Task<int> DeleteAsync(SkillProfile item)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        try
        {
            db.SkillProfiles.Remove(item);
            int result = await db.SaveChangesAsync();

            _syncService?.TriggerSyncAsync().ConfigureAwait(false);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in DeleteAsync");
            return -1;
        }
    }

    public async Task<SkillProfile?> GetSkillProfileAsync(string skillID)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.SkillProfiles.Where(s => s.Id == skillID).FirstOrDefaultAsync();
    }

    public async Task<SkillProfile?> GetAsync(string skillId)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.SkillProfiles.FirstOrDefaultAsync(s => s.Id == skillId);
    }

    private async Task<string> ResolveStarterLanguageAsync(ApplicationDbContext db, string? language)
    {
        if (!string.IsNullOrWhiteSpace(language))
            return language.Trim();

        var userId = ActiveUserId;
        if (!string.IsNullOrEmpty(userId))
        {
            var profileLanguage = await db.UserProfiles
                .Where(p => p.Id == userId)
                .Select(p => p.TargetLanguage)
                .FirstOrDefaultAsync();

            if (!string.IsNullOrWhiteSpace(profileLanguage))
                return profileLanguage.Trim();
        }

        return "English";
    }

    private static List<SkillProfile> BuildStarterProfiles(string language)
    {
        return new List<SkillProfile>
        {
            new()
            {
                Title = "Everyday Small Talk",
                Description = $"Practice short {language} greetings, follow-up questions, polite reactions, and smooth ways to keep casual conversations going."
            },
            new()
            {
                Title = "Story Retelling and Opinions",
                Description = $"Practice retelling what you watched or read in {language}, explaining key details, and adding simple opinions with reasons."
            },
            new()
            {
                Title = "Travel and Directions",
                Description = $"Practice asking for directions, checking in, ordering food, and solving common travel problems in {language}."
            },
            new()
            {
                Title = "Work Meetings and Updates",
                Description = $"Practice clear {language} status updates, clarifying questions, polite disagreement, and next-step language for meetings."
            },
            new()
            {
                Title = "Problem Solving and Support",
                Description = $"Practice describing issues, confirming details, apologizing politely, and offering solutions in {language}."
            }
        };
    }
}
