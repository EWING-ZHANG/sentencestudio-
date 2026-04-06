namespace SentenceStudio.WebUI.Services;

public sealed class ConversationSpeechCapabilities
{
    public bool IsSecureContext { get; set; }

    public bool SupportsMicrophoneAccess { get; set; }

    public bool SupportsSpeechRecognition { get; set; }

    public string PermissionState { get; set; } = "unknown";
}
