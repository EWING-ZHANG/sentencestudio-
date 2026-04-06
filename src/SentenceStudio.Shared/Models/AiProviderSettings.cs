namespace SentenceStudio.Shared.Models;

public sealed class AiProviderSettings
{
    public string Selected { get; set; } = "primary";

    public AiProviderProfile Primary { get; set; } = new();

    public AiProviderProfile Fallback { get; set; } = new()
    {
        Provider = AiProviderKinds.CodexCli,
        Model = "gpt-5.3-codex"
    };
}

public sealed class AiProviderProfile
{
    public string Provider { get; set; } = AiProviderKinds.OpenAI;

    public string? ApiKey { get; set; }

    public string? Model { get; set; }

    public string? BaseUrl { get; set; }
}

public static class AiProviderKinds
{
    public const string OpenAI = "openai";
    public const string Codex = "codex";
    public const string CodexCli = "codex-cli";
    public const string OpenAICompatible = "openai-compatible";
}
