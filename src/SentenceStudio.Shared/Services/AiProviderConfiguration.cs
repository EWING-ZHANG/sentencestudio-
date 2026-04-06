using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;
using OpenAI.Audio;
using OpenAI.Images;
using SentenceStudio.Shared.Models;

namespace SentenceStudio.Services;

public sealed record ResolvedAiProvider(
    string ProfileName,
    string Provider,
    string ApiKey,
    string Model,
    Uri? BaseUrl)
{
    public bool UsesOpenAiSdk => Provider is AiProviderKinds.OpenAI or AiProviderKinds.Codex or AiProviderKinds.OpenAICompatible;

    public bool UsesCodexCli => Provider == AiProviderKinds.CodexCli;

    public OpenAIClient CreateOpenAiClient()
    {
        if (!UsesOpenAiSdk)
        {
            throw new NotSupportedException($"Provider '{Provider}' does not expose an OpenAI SDK client.");
        }

        EnsureApiKey();

        var credential = new ApiKeyCredential(ApiKey);
        var options = BuildOptions();

        return options is null
            ? new OpenAIClient(credential)
            : new OpenAIClient(credential, options);
    }

    public IChatClient CreateChatClient() =>
        UsesCodexCli
            ? new CodexCliChatClient(Model, bridgeUrl: BaseUrl)
            : CreateOpenAiClient().GetChatClient(Model).AsIChatClient();

    public AudioClient CreateAudioClient(string modelId)
    {
        if (!UsesOpenAiSdk)
        {
            throw new NotSupportedException($"Provider '{Provider}' does not support direct OpenAI audio clients.");
        }

        EnsureApiKey();

        var credential = new ApiKeyCredential(ApiKey);
        var options = BuildOptions();

        return options is null
            ? new AudioClient(modelId, credential)
            : new AudioClient(modelId, credential, options);
    }

    public ImageClient CreateImageClient(string modelId)
    {
        if (!UsesOpenAiSdk)
        {
            throw new NotSupportedException($"Provider '{Provider}' does not support direct OpenAI image clients.");
        }

        EnsureApiKey();

        var credential = new ApiKeyCredential(ApiKey);
        var options = BuildOptions();

        return options is null
            ? new ImageClient(modelId, credential)
            : new ImageClient(modelId, credential, options);
    }

    private OpenAIClientOptions? BuildOptions()
    {
        if (BaseUrl is null)
        {
            return null;
        }

        return new OpenAIClientOptions
        {
            Endpoint = BaseUrl
        };
    }

    private void EnsureApiKey()
    {
        if (!AiProviderConfiguration.HasUsableApiKey(ApiKey))
        {
            throw new InvalidOperationException($"Provider '{Provider}' requires a usable API key.");
        }
    }
}

public sealed record ResolvedAiProviders(
    ResolvedAiProvider? Primary,
    ResolvedAiProvider? Fallback,
    ResolvedAiProvider? Active);

public static class AiProviderConfiguration
{
    private const string PlaceholderApiKey = "not-configured";

    public static ResolvedAiProviders Resolve(IConfiguration configuration)
    {
        var primary = ResolveProfile(
            configuration,
            "AI:Primary",
            profileName: "primary",
            defaultProvider: AiProviderKinds.OpenAI,
            inheritedApiKey: null,
            inheritedBaseUrl: null,
            allowLegacyKeyFallback: true);

        var fallback = ResolveProfile(
            configuration,
            "AI:Fallback",
            profileName: "fallback",
            defaultProvider: AiProviderKinds.CodexCli,
            inheritedApiKey: primary?.ApiKey,
            inheritedBaseUrl: primary?.BaseUrl,
            allowLegacyKeyFallback: false);

        var selectedProfile = NormalizeSelectedProfile(configuration["AI:Selected"]);
        var active = selectedProfile == "fallback"
            ? fallback ?? primary
            : primary ?? fallback;

        return new ResolvedAiProviders(primary, fallback, active);
    }

    public static ResolvedAiProvider? ResolveActive(IConfiguration configuration, bool allowPlaceholder = false)
    {
        var resolved = Resolve(configuration);
        if (resolved.Active is not null)
        {
            return resolved.Active;
        }

        if (!allowPlaceholder)
        {
            return null;
        }

        var selectedProfile = NormalizeSelectedProfile(configuration["AI:Selected"]);
        var section = selectedProfile == "fallback" ? "AI:Fallback" : "AI:Primary";
        var defaultProvider = selectedProfile == "fallback" ? AiProviderKinds.CodexCli : AiProviderKinds.OpenAI;
        var inheritedBaseUrl = selectedProfile == "fallback" ? resolved.Primary?.BaseUrl : null;

        var provider = NormalizeProvider(configuration[$"{section}:Provider"], defaultProvider);
        var model = FirstNonEmpty(configuration[$"{section}:Model"], GetDefaultModel(provider))!;
        var baseUrl = ParseBaseUrl(FirstNonEmpty(configuration[$"{section}:BaseUrl"], inheritedBaseUrl?.ToString()));

        return new ResolvedAiProvider(selectedProfile, provider, PlaceholderApiKey, model, baseUrl);
    }

    public static bool HasUsableApiKey(string? apiKey) =>
        !string.IsNullOrWhiteSpace(apiKey)
        && !string.Equals(apiKey, PlaceholderApiKey, StringComparison.OrdinalIgnoreCase);

    private static ResolvedAiProvider? ResolveProfile(
        IConfiguration configuration,
        string section,
        string profileName,
        string defaultProvider,
        string? inheritedApiKey,
        Uri? inheritedBaseUrl,
        bool allowLegacyKeyFallback)
    {
        var provider = NormalizeProvider(configuration[$"{section}:Provider"], defaultProvider);
        var apiKey = FirstNonEmpty(
            configuration[$"{section}:ApiKey"],
            allowLegacyKeyFallback ? configuration["AI:OpenAI:ApiKey"] : null,
            allowLegacyKeyFallback ? configuration["Settings:OpenAIKey"] : null,
            inheritedApiKey);

        if (ProviderRequiresApiKey(provider) && !HasUsableApiKey(apiKey))
        {
            return null;
        }

        if (!ProviderRequiresApiKey(provider) && string.IsNullOrWhiteSpace(apiKey))
        {
            apiKey = PlaceholderApiKey;
        }

        var model = FirstNonEmpty(configuration[$"{section}:Model"], GetDefaultModel(provider))!;
        var baseUrl = ParseBaseUrl(FirstNonEmpty(configuration[$"{section}:BaseUrl"], inheritedBaseUrl?.ToString()));

        return new ResolvedAiProvider(profileName, provider, apiKey ?? PlaceholderApiKey, model, baseUrl);
    }

    private static bool ProviderRequiresApiKey(string provider) =>
        !string.Equals(provider, AiProviderKinds.CodexCli, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeSelectedProfile(string? selectedProfile) =>
        string.Equals(selectedProfile, "fallback", StringComparison.OrdinalIgnoreCase)
            ? "fallback"
            : "primary";

    private static string NormalizeProvider(string? provider, string defaultProvider)
    {
        if (string.IsNullOrWhiteSpace(provider))
        {
            return defaultProvider;
        }

        if (string.Equals(provider, AiProviderKinds.CodexCli, StringComparison.OrdinalIgnoreCase))
        {
            return AiProviderKinds.CodexCli;
        }

        if (string.Equals(provider, AiProviderKinds.Codex, StringComparison.OrdinalIgnoreCase))
        {
            return AiProviderKinds.Codex;
        }

        if (string.Equals(provider, AiProviderKinds.OpenAICompatible, StringComparison.OrdinalIgnoreCase))
        {
            return AiProviderKinds.OpenAICompatible;
        }

        return AiProviderKinds.OpenAI;
    }

    private static string GetDefaultModel(string provider) =>
        provider switch
        {
            AiProviderKinds.CodexCli => "gpt-5.3-codex",
            AiProviderKinds.Codex => "gpt-5.3-codex",
            _ => "gpt-4o-mini"
        };

    private static Uri? ParseBaseUrl(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ? uri : null;

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}

