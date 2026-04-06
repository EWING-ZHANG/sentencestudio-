using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace SentenceStudio.Services;

public sealed class CodexCliChatClient : IChatClient
{
    private static readonly Uri ProviderUri = new("https://developers.openai.com/codex/cli");
    private static readonly TimeSpan BridgeTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan LocalExecutionTimeout = TimeSpan.FromSeconds(90);
    private static readonly string[] FallbackCommandPaths =
    [
        "/home/ubuntu/.local/npm/bin/codex",
        "/usr/local/bin/codex",
        "/usr/bin/codex"
    ];
    private readonly Uri? _bridgeUrl;
    private readonly string _command;
    private readonly string? _defaultModel;
    private readonly string? _configuredReasoningEffort;
    private readonly HttpClient _httpClient;
    private readonly ILogger<CodexCliChatClient>? _logger;

    public CodexCliChatClient(
        string? defaultModel = null,
        string command = "codex",
        Uri? bridgeUrl = null,
        ILogger<CodexCliChatClient>? logger = null,
        HttpClient? httpClient = null)
    {
        _defaultModel = string.IsNullOrWhiteSpace(defaultModel) ? null : defaultModel;
        _configuredReasoningEffort = NormalizeReasoningEffort(
            Environment.GetEnvironmentVariable("AI__Fallback__ReasoningEffort")
            ?? Environment.GetEnvironmentVariable("CODEX_MODEL_REASONING_EFFORT"));
        _command = string.IsNullOrWhiteSpace(command) ? "codex" : command;
        _bridgeUrl = bridgeUrl;
        _logger = logger;
        _httpClient = httpClient ?? new HttpClient();
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var request = await BuildRequestAsync(messages, options, cancellationToken);
        var responseText = await ExecuteAsync(request, cancellationToken);

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, responseText))
        {
            CreatedAt = DateTimeOffset.UtcNow,
            ModelId = request.ModelId,
            RawRepresentation = responseText
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text ?? string.Empty);
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceType == typeof(IChatClient) || serviceType.IsAssignableFrom(GetType()))
        {
            return this;
        }

        if (serviceType == typeof(ChatClientMetadata))
        {
            return new ChatClientMetadata("codex-cli", ProviderUri, _defaultModel);
        }

        return null;
    }

    private async Task<CodexCliRequest> BuildRequestAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options,
        CancellationToken cancellationToken)
    {
        var workingDirectory = Path.Combine(Path.GetTempPath(), "sentencestudio-codex", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workingDirectory);

        var imageFiles = new List<string>();
        var bridgeImages = new List<BridgeImageAttachment>();
        var prompt = new StringBuilder();
        var schemaJson = TryGetSchemaJson(options?.ResponseFormat);

        prompt.AppendLine("You are answering a request for a language-learning application.");
        prompt.AppendLine("This is not a coding task. Do not inspect repositories or modify files.");
        prompt.AppendLine("Answer only from the conversation content provided below.");
        prompt.AppendLine();

        if (!string.IsNullOrWhiteSpace(options?.Instructions))
        {
            prompt.AppendLine("Additional instructions:");
            prompt.AppendLine(options.Instructions.Trim());
            prompt.AppendLine();
        }

        prompt.AppendLine("Conversation:");

        foreach (var message in messages)
        {
            var role = message.Role.ToString().ToUpperInvariant();
            prompt.AppendLine("<" + role + ">");

            if (!string.IsNullOrWhiteSpace(message.Text))
            {
                prompt.AppendLine(message.Text.Trim());
            }

            var messageImageCount = 0;
            foreach (var dataContent in message.Contents.OfType<DataContent>())
            {
                if (!dataContent.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (_bridgeUrl is not null)
                {
                    var bridgeImage = await BuildBridgeImageAsync(dataContent, cancellationToken);
                    bridgeImages.Add(bridgeImage);
                }
                else
                {
                    var imageFile = await MaterializeImageAsync(dataContent, workingDirectory, imageFiles.Count + 1, cancellationToken);
                    imageFiles.Add(imageFile);
                }

                messageImageCount++;
            }

            if (messageImageCount > 0)
            {
                prompt.AppendLine("[" + messageImageCount + " image attachment(s) included with this message.]");
            }

            prompt.AppendLine("</" + role + ">");
            prompt.AppendLine();
        }

        if (schemaJson is not null)
        {
            prompt.AppendLine("Return only valid JSON that matches the provided output schema exactly.");
        }
        else
        {
            prompt.AppendLine("Return only the final answer text, with no prefatory or trailing commentary.");
        }

        var modelId = options?.ModelId ?? _defaultModel;

        return new CodexCliRequest(
            prompt.ToString(),
            modelId,
            ResolveReasoningEffort(modelId),
            schemaJson,
            workingDirectory,
            imageFiles,
            bridgeImages);
    }

    private async Task<string> ExecuteAsync(CodexCliRequest request, CancellationToken cancellationToken)
    {
        try
        {
            if (_bridgeUrl is not null)
            {
                try
                {
                    return await ExecuteViaBridgeAsync(request, cancellationToken);
                }
                catch (Exception bridgeEx)
                {
                    var localCommand = TryResolveCommandPath();
                    if (localCommand is null)
                    {
                        throw;
                    }

                    _logger?.LogWarning(
                        bridgeEx,
                        "Codex bridge at {BridgeUrl} failed. Falling back to local CLI command {Command}.",
                        _bridgeUrl,
                        localCommand);

                    return await ExecuteLocallyAsync(request, localCommand, cancellationToken);
                }
            }

            return await ExecuteLocallyAsync(request, ResolveCommandPath(), cancellationToken);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            _logger?.LogError(ex, "Codex CLI execution failed");
            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(request.WorkingDirectory))
                {
                    Directory.Delete(request.WorkingDirectory, recursive: true);
                }
            }
            catch (Exception cleanupEx)
            {
                _logger?.LogDebug(cleanupEx, "Failed to clean temporary Codex CLI directory {Directory}", request.WorkingDirectory);
            }
        }
    }

    private async Task<string> ExecuteLocallyAsync(CodexCliRequest request, string resolvedCommand, CancellationToken cancellationToken)
    {
        var outputPath = Path.Combine(request.WorkingDirectory, "last-message.txt");
        string? schemaPath = null;

        if (request.SchemaJson is not null)
        {
            schemaPath = Path.Combine(request.WorkingDirectory, "output-schema.json");
            await File.WriteAllTextAsync(schemaPath, request.SchemaJson, cancellationToken);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = resolvedCommand,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = request.WorkingDirectory
        };

        startInfo.ArgumentList.Add("exec");
        startInfo.ArgumentList.Add("--skip-git-repo-check");
        startInfo.ArgumentList.Add("--ephemeral");
        startInfo.ArgumentList.Add("--sandbox");
        startInfo.ArgumentList.Add("read-only");
        startInfo.ArgumentList.Add("--color");
        startInfo.ArgumentList.Add("never");
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(request.WorkingDirectory);

        if (!string.IsNullOrWhiteSpace(request.ModelId))
        {
            startInfo.ArgumentList.Add("-m");
            startInfo.ArgumentList.Add(request.ModelId!);
        }

        if (!string.IsNullOrWhiteSpace(request.ReasoningEffort))
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("model_reasoning_effort=" + request.ReasoningEffort);
        }

        foreach (var imageFile in request.ImageFiles)
        {
            startInfo.ArgumentList.Add("--image");
            startInfo.ArgumentList.Add(imageFile);
        }

        if (schemaPath is not null)
        {
            startInfo.ArgumentList.Add("--output-schema");
            startInfo.ArgumentList.Add(schemaPath);
        }

        startInfo.ArgumentList.Add("--output-last-message");
        startInfo.ArgumentList.Add(outputPath);
        startInfo.ArgumentList.Add("-");
        startInfo.Environment["TERM"] = "dumb";
        startInfo.Environment["PATH"] = BuildCodexPath();

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        using var localTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        localTimeoutCts.CancelAfter(LocalExecutionTimeout);
        using var cancellationRegistration = localTimeoutCts.Token.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
        });

        await process.StandardInput.WriteAsync(request.Prompt);
        await process.StandardInput.FlushAsync();
        process.StandardInput.Close();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            await process.WaitForExitAsync(localTimeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"Codex CLI timed out after {LocalExecutionTimeout.TotalSeconds:0} seconds.");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        var responseText = File.Exists(outputPath)
            ? await File.ReadAllTextAsync(outputPath, cancellationToken)
            : stdout.Trim();

        if (process.ExitCode != 0)
        {
            throw BuildExecutionException(stdout, stderr);
        }

        if (string.IsNullOrWhiteSpace(responseText))
        {
            throw new InvalidOperationException("Codex CLI returned an empty response.");
        }

        return responseText.Trim();
    }

    private async Task<string> ExecuteViaBridgeAsync(CodexCliRequest request, CancellationToken cancellationToken)
    {
        var endpoint = BuildBridgeEndpoint("chat");
        var payload = new CodexBridgeRequest(request.Prompt, request.ModelId, request.SchemaJson, request.BridgeImages);

        using var bridgeTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bridgeTimeoutCts.CancelAfter(BridgeTimeout);
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsJsonAsync(endpoint, payload, bridgeTimeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"Codex bridge at {endpoint} timed out after {BridgeTimeout.TotalSeconds:0} seconds.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Codex bridge request failed: {(int)response.StatusCode} {response.ReasonPhrase}. {responseBody}".Trim());
            }

            var bridgeResponse = JsonSerializer.Deserialize<CodexBridgeResponse>(responseBody);
            if (!string.IsNullOrWhiteSpace(bridgeResponse?.Error))
            {
                throw new InvalidOperationException("Codex bridge execution failed: " + bridgeResponse.Error);
            }

            if (string.IsNullOrWhiteSpace(bridgeResponse?.ResponseText))
            {
                throw new InvalidOperationException("Codex bridge returned an empty response.");
            }

            return bridgeResponse.ResponseText.Trim();
        }
    }

    private Uri BuildBridgeEndpoint(string relativePath)
    {
        if (_bridgeUrl is null)
        {
            throw new InvalidOperationException("Codex bridge URL is not configured.");
        }

        var baseUrl = _bridgeUrl.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
            ? _bridgeUrl
            : new Uri(_bridgeUrl.AbsoluteUri + "/", UriKind.Absolute);

        return new Uri(baseUrl, relativePath);
    }

    private InvalidOperationException BuildExecutionException(string stdout, string stderr)
    {
        var details = string.Join(
            Environment.NewLine,
            new[] { stderr?.Trim(), stdout?.Trim() }.Where(value => !string.IsNullOrWhiteSpace(value)));

        if (details.Contains("403 Forbidden", StringComparison.OrdinalIgnoreCase))
        {
            return new InvalidOperationException(
                "Codex CLI reached the remote Codex endpoint, but the request was rejected with HTTP 403. " +
                "The current server-side Codex session or proxy route is not authorized for this model.");
        }

        if (details.Contains("Not logged in", StringComparison.OrdinalIgnoreCase) ||
            details.Contains("codex login", StringComparison.OrdinalIgnoreCase))
        {
            return new InvalidOperationException(
                "Codex CLI is not logged in on this server. Run codex login --device-auth as the service user first.");
        }

        return new InvalidOperationException("Codex CLI execution failed: " + details);
    }

    private string ResolveCommandPath() =>
        TryResolveCommandPath()
        ?? throw new InvalidOperationException(
            "Codex CLI executable was not found. Expected 'codex' on PATH or /home/ubuntu/.local/npm/bin/codex.");

    private string? TryResolveCommandPath()
    {
        if (File.Exists(_command))
        {
            return _command;
        }

        var fromPath = TryFindOnPath(_command);
        if (!string.IsNullOrWhiteSpace(fromPath))
        {
            return fromPath;
        }

        return FallbackCommandPaths.FirstOrDefault(File.Exists);
    }

    private static string? TryFindOnPath(string command)
    {
        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue))
        {
            return null;
        }

        foreach (var pathSegment in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(pathSegment, command);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private static string BuildCodexPath()
    {
        var existingPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var pathEntries = new List<string> { "/home/ubuntu/.local/npm/bin" };
        pathEntries.AddRange(existingPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        return string.Join(
            Path.PathSeparator,
            pathEntries.Distinct(StringComparer.Ordinal));
    }

    private static string? TryGetSchemaJson(ChatResponseFormat? responseFormat)
    {
        if (responseFormat is ChatResponseFormatJson jsonFormat && jsonFormat.Schema is JsonElement schema)
        {
            return schema.GetRawText();
        }

        return null;
    }

    private string? ResolveReasoningEffort(string? modelId)
    {
        if (!string.IsNullOrWhiteSpace(_configuredReasoningEffort))
        {
            return _configuredReasoningEffort;
        }

        if (!string.IsNullOrWhiteSpace(modelId) &&
            modelId.Contains("mini", StringComparison.OrdinalIgnoreCase))
        {
            return "medium";
        }

        return null;
    }

    private static string? NormalizeReasoningEffort(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "none" => "none",
            "minimal" => "minimal",
            "low" => "low",
            "medium" => "medium",
            "high" => "high",
            "xhigh" => "xhigh",
            _ => null
        };
    }

    private async Task<BridgeImageAttachment> BuildBridgeImageAsync(DataContent dataContent, CancellationToken cancellationToken)
    {
        var mediaType = string.IsNullOrWhiteSpace(dataContent.MediaType) ? "image/jpeg" : dataContent.MediaType;
        var bytes = await ReadImageBytesAsync(dataContent, cancellationToken);
        return new BridgeImageAttachment(mediaType, BuildDataUri(mediaType, bytes));
    }

    private async Task<string> MaterializeImageAsync(
        DataContent dataContent,
        string workingDirectory,
        int index,
        CancellationToken cancellationToken)
    {
        var extension = GetExtension(dataContent.MediaType);
        var imagePath = Path.Combine(workingDirectory, "attachment-" + index + extension);
        var bytes = await ReadImageBytesAsync(dataContent, cancellationToken);
        await File.WriteAllBytesAsync(imagePath, bytes, cancellationToken);
        return imagePath;
    }

    private async Task<byte[]> ReadImageBytesAsync(DataContent dataContent, CancellationToken cancellationToken)
    {
        var sourceReference = dataContent.Uri;

        if (string.IsNullOrWhiteSpace(sourceReference))
        {
            throw new InvalidOperationException("Image content did not include a source URI.");
        }

        if (TryDecodeDataUri(sourceReference, out var bytes))
        {
            return bytes;
        }

        if (Uri.TryCreate(sourceReference, UriKind.Absolute, out var absoluteUri))
        {
            if (absoluteUri.IsFile)
            {
                return await File.ReadAllBytesAsync(absoluteUri.LocalPath, cancellationToken);
            }

            return await _httpClient.GetByteArrayAsync(absoluteUri, cancellationToken);
        }

        var localPath = Path.GetFullPath(sourceReference);
        return await File.ReadAllBytesAsync(localPath, cancellationToken);
    }

    private static bool TryDecodeDataUri(string value, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (!value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var commaIndex = value.IndexOf(",", StringComparison.Ordinal);
        if (commaIndex < 0)
        {
            return false;
        }

        var metadata = value.Substring(5, commaIndex - 5);
        var payload = Uri.UnescapeDataString(value[(commaIndex + 1)..]);

        if (metadata.Contains(";base64", StringComparison.OrdinalIgnoreCase))
        {
            bytes = Convert.FromBase64String(payload);
            return true;
        }

        bytes = Encoding.UTF8.GetBytes(payload);
        return true;
    }

    private static string BuildDataUri(string mediaType, byte[] bytes) =>
        $"data:{mediaType};base64,{Convert.ToBase64String(bytes)}";

    private static string GetExtension(string mediaType) =>
        mediaType.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            _ => ".jpg"
        };

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private sealed record CodexCliRequest(
        string Prompt,
        string? ModelId,
        string? ReasoningEffort,
        string? SchemaJson,
        string WorkingDirectory,
        IReadOnlyList<string> ImageFiles,
        IReadOnlyList<BridgeImageAttachment> BridgeImages);

    private sealed record CodexBridgeRequest(
        string Prompt,
        string? ModelId,
        string? SchemaJson,
        IReadOnlyList<BridgeImageAttachment> Images);

    private sealed record CodexBridgeResponse(
        string? ResponseText,
        string? Error);

    private sealed record BridgeImageAttachment(
        string MediaType,
        string DataUri);
}
