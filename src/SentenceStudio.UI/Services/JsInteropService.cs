using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace SentenceStudio.WebUI.Services;

/// <summary>
/// JS interop for Chart.js and Tom Select.
/// Audio, speech, and file operations use native C# services directly via DI.
/// </summary>
public class JsInteropService : IAsyncDisposable
{
    private static readonly string[] ModulePaths =
    [
        "./_content/SentenceStudio.UI/js/app.js",
        "./js/app.js"
    ];

    private readonly IJSRuntime _js;
    private IJSObjectReference? _module;

    public JsInteropService(IJSRuntime js)
    {
        _js = js;
    }

    private async Task<IJSObjectReference> GetModuleAsync()
    {
        if (_module is not null)
        {
            return _module;
        }

        List<Exception>? failures = null;

        foreach (var modulePath in ModulePaths)
        {
            try
            {
                _module = await _js.InvokeAsync<IJSObjectReference>("import", modulePath);
                return _module;
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException)
            {
                failures ??= [];
                failures.Add(ex);
            }
        }

        throw new AggregateException("Unable to load the SentenceStudio JS interop module.", failures ?? []);
    }

    public async Task CreateDoughnutChartAsync(string canvasId, string[] labels, double[] values, string[] colors)
    {
        var module = await GetModuleAsync();
        await module.InvokeVoidAsync("createDoughnutChart", canvasId, labels, values, colors);
    }

    public async Task UpdateChartDataAsync(string canvasId, double[] values)
    {
        var module = await GetModuleAsync();
        await module.InvokeVoidAsync("updateChartData", canvasId, values);
    }

    public async Task InitTomSelectAsync(string elementId, object[] options, bool multiple = false)
    {
        var module = await GetModuleAsync();
        await module.InvokeVoidAsync("initTomSelect", elementId, options, multiple);
    }

    public async Task<string[]> GetTomSelectValuesAsync(string elementId)
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<string[]>("getTomSelectValues", elementId);
    }

    public async Task DestroyTomSelectAsync(string elementId)
    {
        var module = await GetModuleAsync();
        await module.InvokeVoidAsync("destroyTomSelect", elementId);
    }

    public async Task CopyToClipboardAsync(string text)
    {
        await _js.InvokeVoidAsync("navigator.clipboard.writeText", text);
    }

    public async Task<bool> SpeakTextAsync(string text, string language)
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<bool>("speakText", text, language);
    }

    public async Task<bool> SpeakConversationTextAsync(string text, string language, object dotNetRef)
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<bool>("speakConversationText", text, language, dotNetRef);
    }

    public async Task StopSpeechAsync()
    {
        var module = await GetModuleAsync();
        await module.InvokeVoidAsync("stopSpeech");
    }

    public async Task<bool> IsSpeechRecognitionSupportedAsync()
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<bool>("isSpeechRecognitionSupported");
    }

    public async Task<bool> ConfigureConversationSpeechAsync(object dotNetRef, string language, int silenceDelayMs = 1700)
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<bool>("configureConversationSpeech", dotNetRef, language, silenceDelayMs);
    }

    public async Task<ConversationSpeechCapabilities> GetConversationSpeechCapabilitiesAsync()
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<ConversationSpeechCapabilities>("getConversationSpeechCapabilities");
    }

    public async Task<string> GetConversationMicrophonePermissionStateAsync()
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<string>("getConversationMicrophonePermissionState");
    }

    public async Task<string> RequestConversationMicrophoneAccessAsync()
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<string>("requestConversationMicrophoneAccess");
    }

    public async Task<bool> StartConversationSpeechRecognitionAsync(string language)
    {
        var module = await GetModuleAsync();
        return await module.InvokeAsync<bool>("startConversationSpeechRecognition", language);
    }

    public async Task StopConversationSpeechRecognitionAsync(bool preserveWarmStream = false)
    {
        var module = await GetModuleAsync();
        await module.InvokeVoidAsync("stopConversationSpeechRecognition", preserveWarmStream);
    }

    public async Task ScrollElementToBottomAsync(ElementReference element)
    {
        var module = await GetModuleAsync();
        await module.InvokeVoidAsync("scrollElementToBottom", element);
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is not null)
        {
            await _module.DisposeAsync();
        }
    }
}
