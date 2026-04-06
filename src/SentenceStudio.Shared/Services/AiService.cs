using Microsoft.Extensions.Configuration;
using OpenAI.Audio;
using Microsoft.Extensions.AI;
using Microsoft.Agents.AI;
using OpenAI.Images;
using Microsoft.Extensions.Logging;
using System.Net.Http;
using CommunityToolkit.Mvvm.Messaging;
using SentenceStudio.Abstractions;
using SentenceStudio.Messages;
using SentenceStudio.Services.Api;
using System.Collections;

namespace SentenceStudio.Services;

public class AiService {

    private readonly string _openAiApiKey;
    private readonly IChatClient _client;
    private readonly AudioClient _audio;
    private readonly ImageClient _image;
    private readonly ILogger<AiService> _logger;
    private readonly IConnectivityService _connectivity;
    private readonly IAiGatewayClient? _aiGatewayClient;
    private readonly ISpeechGatewayClient? _speechGatewayClient;
    private readonly bool _preferDirectClientForPrompts;
    public AiService(
        IConfiguration configuration,
        IChatClient client,
        ILogger<AiService> logger,
        IConnectivityService connectivity,
        IAiGatewayClient? aiGatewayClient = null,
        ISpeechGatewayClient? speechGatewayClient = null)
    {
        _client = client;
        _logger = logger;
        _connectivity = connectivity;
        _aiGatewayClient = aiGatewayClient;
        _speechGatewayClient = speechGatewayClient;
        _openAiApiKey = configuration.GetRequiredSection("Settings").Get<Settings>().OpenAIKey;
        _preferDirectClientForPrompts =
            AiProviderConfiguration.ResolveActive(configuration, allowPlaceholder: true)?.UsesCodexCli == true;

        // _client = new OpenAIClient(_openAiApiKey).AsChatClient(modelId: "gpt-4o-mini");
        _audio = new("tts-1", _openAiApiKey);
        _image = new ImageClient("gpt-4o", _openAiApiKey);
    }

    public async Task<T> SendPrompt<T>(string prompt)
    {
        if (!_connectivity.IsInternetAvailable)
        {
            _logger.LogWarning("No internet connection available for AI prompt");
            WeakReferenceMessenger.Default.Send(new ConnectivityChangedMessage(false));
            return default(T);
        }

        try
        {
            if (_aiGatewayClient != null)
            {
                try
                {
                    var gatewayResult = await _aiGatewayClient.SendPromptAsync<T>(prompt);
                    var hasGatewayResult = HasUsablePromptResult(gatewayResult);
                    _logger.LogDebug("AI gateway response received: {HasResult}", hasGatewayResult);

                    if (hasGatewayResult)
                    {
                        return gatewayResult;
                    }

                    _logger.LogWarning(
                        "AI gateway returned an empty result for {ResponseType}; falling back to direct client",
                        typeof(T).FullName);
                }
                catch (Exception gatewayEx)
                {
                    _logger.LogWarning(
                        gatewayEx,
                        "AI gateway request failed for {ResponseType}; falling back to direct client",
                        typeof(T).FullName);
                }
            }

            if (_preferDirectClientForPrompts)
            {
                _logger.LogDebug(
                    "AI gateway did not return a usable result for {ResponseType}; falling back to direct client",
                    typeof(T).FullName);
            }

            return await SendPromptDirectAsync<T>(prompt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in SendPrompt");
            throw;
        }
    }

    public async Task<string> SendImage(string imagePath, string prompt)
    {
        if (!_connectivity.IsInternetAvailable)
        {
            WeakReferenceMessenger.Default.Send(new ConnectivityChangedMessage(false));
            return string.Empty;
        }

        try
        {
            var message = new ChatMessage(ChatRole.User, prompt);
            
            // DataContent requires a data URI (base64), not HTTP URLs
            // Download the image and convert to base64 if it's an HTTP URL
            if (imagePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || 
                imagePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                using var httpClient = new HttpClient();
                var imageBytes = await httpClient.GetByteArrayAsync(imagePath);
                var base64 = Convert.ToBase64String(imageBytes);
                
                // Detect media type from URL or default to jpeg
                var mediaType = imagePath.Contains(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                var dataUri = $"data:{mediaType};base64,{base64}";
                
                message.Contents.Add(new DataContent(new Uri(dataUri), mediaType: mediaType));
            }
            else
            {
                // Assume it's already a data URI or local file
                message.Contents.Add(new DataContent(new Uri(imagePath), mediaType: "image/jpeg"));
            }

            var response = await _client.GetResponseAsync<string>(new List<ChatMessage> { message });

            _logger.LogDebug("SendImage response received: {ResponseLength} chars", response.Result?.Length ?? 0);
            return response.Result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred in SendImage for path {ImagePath}", imagePath);
            return string.Empty;
        }
    }

    public async Task<Stream> TextToSpeechAsync(string text, string voice, float speed = 1.0f)
    {
        if (!_connectivity.IsInternetAvailable)
        {
            WeakReferenceMessenger.Default.Send(new ConnectivityChangedMessage(false));  
            return default(Stream);
        }

        if (_speechGatewayClient != null)
        {
            var stream = await _speechGatewayClient.SynthesizeAsync(text, voice, speed);
            if (stream != null)
            {
                return stream;
            }
        }

        // Direct client fallback for standalone (non-Aspire) mode
        var aiClient = new AIClient(_openAiApiKey, _connectivity);
        return await aiClient.TextToSpeechAsync(text, voice, speed);
    }

    private static bool HasUsablePromptResult<T>(T? result)
    {
        if (result is null)
        {
            return false;
        }

        if (result is string text)
        {
            return !string.IsNullOrWhiteSpace(text);
        }

        return HasMeaningfulValue(result, depth: 0);
    }

    private static bool HasMeaningfulValue(object? value, int depth)
    {
        if (value is null)
        {
            return false;
        }

        if (depth > 4)
        {
            return true;
        }

        if (value is string text)
        {
            return !string.IsNullOrWhiteSpace(text);
        }

        if (value is IEnumerable enumerable and not byte[])
        {
            foreach (var item in enumerable)
            {
                if (HasMeaningfulValue(item, depth + 1))
                {
                    return true;
                }
            }

            return false;
        }

        var valueType = value.GetType();
        if (valueType.IsPrimitive || value is decimal || value is DateTime || value is DateTimeOffset || value is Guid || valueType.IsEnum)
        {
            return true;
        }

        foreach (var propertyName in new[] { "Message", "Response", "Text" })
        {
            var property = valueType.GetProperty(propertyName);
            if (property?.PropertyType == typeof(string) && HasMeaningfulValue(property.GetValue(value), depth + 1))
            {
                return true;
            }
        }

        var properties = valueType.GetProperties()
            .Where(property => property.CanRead && property.GetIndexParameters().Length == 0);

        foreach (var property in properties)
        {
            if (HasMeaningfulValue(property.GetValue(value), depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<T> SendPromptDirectJsonFallbackAsync<T>(string prompt)
    {
        var fallbackPrompt = StructuredJsonFallback.BuildLooseJsonPrompt(prompt, typeof(T));
        var response = await _client.GetResponseAsync<string>(fallbackPrompt);
        var responseText = response?.Text ?? response?.Result ?? string.Empty;
        var parsed = StructuredJsonFallback.DeserializeJsonPayload<T>(responseText);

        if (!HasUsablePromptResult(parsed))
        {
            throw new InvalidOperationException($"AI direct JSON-text fallback returned an empty result for {typeof(T).FullName}.");
        }

        _logger.LogDebug("AI direct JSON-text fallback parsed for {ResponseType}", typeof(T).FullName);
        return parsed;
    }

    private async Task<T> SendPromptDirectAsync<T>(string prompt)
    {
        _logger.LogDebug("Sending prompt to AI via direct client (length: {PromptLength} chars)", prompt?.Length ?? 0);
        try
        {
            var response = await _client.GetResponseAsync<T>(prompt);
            var result = response != null ? response.Result : default;
            var hasResult = HasUsablePromptResult(result);
            _logger.LogDebug("AI direct response received: {HasResult}", hasResult);

            if (hasResult || typeof(T) == typeof(string))
            {
                return result!;
            }

            _logger.LogWarning(
                "Structured AI direct response was empty for {ResponseType}; retrying with JSON-text fallback",
                typeof(T).FullName);

            return await SendPromptDirectJsonFallbackAsync<T>(prompt);
        }
        catch (Exception ex) when (StructuredJsonFallback.RequiresJsonTextFallback(ex, typeof(T)))
        {
            _logger.LogWarning(
                ex,
                "Structured AI response failed for {ResponseType}; retrying with JSON-text fallback",
                typeof(T).FullName);

            return await SendPromptDirectJsonFallbackAsync<T>(prompt);
        }
    }
}
    
