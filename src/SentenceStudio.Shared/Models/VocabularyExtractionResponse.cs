using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SentenceStudio.Shared.Models;

/// <summary>
/// AI response DTO for learning items extracted from transcript content.
/// Deserialized directly from the LLM's structured output via AiService.SendPrompt&lt;T&gt;.
/// </summary>
public class VocabularyExtractionResponse
{
    [JsonPropertyName("vocabulary")]
    public List<ExtractedVocabularyItem> Vocabulary { get; set; } = new();
}

/// <summary>
/// A single learning item extracted from a transcript.
/// This can be a word, phrase, expression, sentence pattern, or short reusable sentence.
/// </summary>
public class ExtractedVocabularyItem
{
    [JsonPropertyName("targetLanguageTerm")]
    [Description("Target-language learning item in normalized reusable form. This may be a word, phrase, expression, sentence pattern, or short sentence.")]
    public string TargetLanguageTerm { get; set; } = string.Empty;

    [JsonPropertyName("nativeLanguageTerm")]
    [Description("Clear, concise meaning or translation in the learner's native language.")]
    public string NativeLanguageTerm { get; set; } = string.Empty;

    [JsonPropertyName("romanization")]
    [Description("Pronunciation guide or romanization when helpful; leave empty for languages that do not need it.")]
    public string? Romanization { get; set; }

    [JsonPropertyName("lemma")]
    [Description("Dictionary or base form when applicable. For phrases or sentence patterns, use the normalized reusable form.")]
    public string? Lemma { get; set; }

    [JsonPropertyName("partOfSpeech")]
    [Description("Best-fit label such as noun, verb, adjective, adverb, phrase, expression, sentence-pattern, sentence, counter, or particle.")]
    public string? PartOfSpeech { get; set; }

    [JsonPropertyName("topikLevel")]
    [Description("General difficulty level from 1 (easiest) to 6 (hardest).")]
    public int TopikLevel { get; set; } = 2;

    [JsonPropertyName("frequencyInTranscript")]
    [Description("Estimated number of times this item appears in or is strongly implied by the transcript.")]
    public int FrequencyInTranscript { get; set; } = 1;

    [JsonPropertyName("exampleSentence")]
    [Description("Actual sentence from the transcript showing this item in context.")]
    public string? ExampleSentence { get; set; }

    [JsonPropertyName("exampleSentenceTranslation")]
    [Description("Native-language translation of the example sentence.")]
    public string? ExampleSentenceTranslation { get; set; }

    [JsonPropertyName("tags")]
    [Description("Comma-separated topic or usage tags. Include phrase, expression, or sentence when helpful.")]
    public string? Tags { get; set; }

    /// <summary>
    /// Converts this extraction DTO into a persistable VocabularyWord.
    /// </summary>
    public VocabularyWord ToVocabularyWord(string language = "English")
    {
        return new VocabularyWord
        {
            TargetLanguageTerm = TargetLanguageTerm,
            NativeLanguageTerm = NativeLanguageTerm,
            Lemma = string.IsNullOrWhiteSpace(Lemma) ? TargetLanguageTerm : Lemma,
            Language = language,
            Tags = Tags
        };
    }
}

