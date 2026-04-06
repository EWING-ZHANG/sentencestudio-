using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SentenceStudio.Data;
using SentenceStudio.Shared.Models;

namespace SentenceStudio.Data;

/// <summary>
/// Repository for example sentence CRUD operations with performance optimizations
/// </summary>
public class ExampleSentenceRepository
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<ExampleSentenceRepository> _logger;

    public ExampleSentenceRepository(ApplicationDbContext context, ILogger<ExampleSentenceRepository> logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <summary>
    /// Get all example sentences for a vocabulary word
    /// </summary>
    public Task<List<ExampleSentence>> GetByVocabularyWordIdAsync(string vocabularyWordId)
    {
        return _context.ExampleSentences
            .Where(es => es.VocabularyWordId == vocabularyWordId)
            .OrderBy(es => es.CreatedAt)
            .ToListAsync();
    }

    /// <summary>
    /// Get core example sentences for a vocabulary word (IsCore = true)
    /// Uses composite index (VocabularyWordId, IsCore) for performance
    /// </summary>
    public Task<List<ExampleSentence>> GetCoreExamplesAsync(string vocabularyWordId)
    {
        return _context.ExampleSentences
            .Where(es => es.VocabularyWordId == vocabularyWordId && es.IsCore)
            .OrderBy(es => es.CreatedAt)
            .ToListAsync();
    }

    /// <summary>
    /// Get example sentence counts for multiple vocabulary words (batch query to avoid N+1)
    /// </summary>
    public async Task<Dictionary<string, int>> GetCountsByVocabularyWordIdsAsync(List<string> vocabularyWordIds)
    {
        if (!vocabularyWordIds.Any())
            return new Dictionary<string, int>();

        return await _context.ExampleSentences
            .Where(es => vocabularyWordIds.Contains(es.VocabularyWordId))
            .GroupBy(es => es.VocabularyWordId)
            .Select(g => new { VocabularyWordId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.VocabularyWordId, x => x.Count);
    }

    /// <summary>
    /// Creates a core example sentence if it does not exist, or backfills missing fields on the existing row.
    /// Returns true when a row was created or updated.
    /// </summary>
    public async Task<bool> CreateOrUpdateCoreAsync(ExampleSentence sentence)
    {
        var normalizedTarget = NormalizeForComparison(sentence.TargetSentence);
        if (string.IsNullOrWhiteSpace(normalizedTarget))
        {
            return false;
        }

        var existing = await _context.ExampleSentences
            .Where(es => es.VocabularyWordId == sentence.VocabularyWordId &&
                         es.LearningResourceId == sentence.LearningResourceId)
            .OrderBy(es => es.Id)
            .ToListAsync();

        var match = existing.FirstOrDefault(es =>
            NormalizeForComparison(es.TargetSentence).Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            sentence.TargetSentence = normalizedTarget;
            sentence.NativeSentence = NormalizeOptionalSentence(sentence.NativeSentence);
            sentence.IsCore = true;
            await CreateAsync(sentence);
            return true;
        }

        var changed = false;
        var normalizedNative = NormalizeOptionalSentence(sentence.NativeSentence);

        if (string.IsNullOrWhiteSpace(match.NativeSentence) && !string.IsNullOrWhiteSpace(normalizedNative))
        {
            match.NativeSentence = normalizedNative;
            changed = true;
        }

        if (!match.IsCore)
        {
            match.IsCore = true;
            changed = true;
        }

        if (changed)
        {
            await UpdateAsync(match);
        }

        return changed;
    }

    /// <summary>
    /// Create a new example sentence
    /// </summary>
    public async Task<ExampleSentence> CreateAsync(ExampleSentence sentence)
    {
        sentence.CreatedAt = DateTime.UtcNow;
        sentence.UpdatedAt = DateTime.UtcNow;

        _context.ExampleSentences.Add(sentence);
        await _context.SaveChangesAsync();

        _logger.LogInformation("? Created example sentence {Id} for word {WordId}",
            sentence.Id, sentence.VocabularyWordId);

        return sentence;
    }

    /// <summary>
    /// Update an existing example sentence
    /// </summary>
    public async Task<ExampleSentence> UpdateAsync(ExampleSentence sentence)
    {
        sentence.UpdatedAt = DateTime.UtcNow;

        _context.ExampleSentences.Update(sentence);
        await _context.SaveChangesAsync();

        _logger.LogInformation("? Updated example sentence {Id}", sentence.Id);

        return sentence;
    }

    /// <summary>
    /// Delete an example sentence
    /// </summary>
    public async Task DeleteAsync(int id)
    {
        var sentence = await _context.ExampleSentences.FindAsync(id);
        if (sentence != null)
        {
            _context.ExampleSentences.Remove(sentence);
            await _context.SaveChangesAsync();

            _logger.LogInformation("??? Deleted example sentence {Id}", id);
        }
    }

    /// <summary>
    /// Toggle the IsCore flag on an example sentence
    /// </summary>
    public async Task<ExampleSentence> SetCoreAsync(int id, bool isCore)
    {
        var sentence = await _context.ExampleSentences.FindAsync(id);
        if (sentence == null)
            throw new InvalidOperationException($"Example sentence {id} not found");

        sentence.IsCore = isCore;
        sentence.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();

        _logger.LogInformation("? Set example sentence {Id} IsCore = {IsCore}", id, isCore);

        return sentence;
    }

    private static string NormalizeForComparison(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private static string? NormalizeOptionalSentence(string? text)
    {
        var normalized = NormalizeForComparison(text ?? string.Empty);
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }
}

