namespace SentenceStudio.Contracts.Speech;

public sealed class SynthesizeResponse
{
    public string? AudioUrl { get; set; }
    public string? SubtitlesVtt { get; set; }
}
