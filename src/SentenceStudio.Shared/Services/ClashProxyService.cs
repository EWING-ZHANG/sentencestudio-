using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using YoutubeExplode;
using YoutubeExplode.Videos;

namespace SentenceStudio.Services;

public sealed class ClashProxyService
{
    private const string DefaultControllerBaseUrl = "http://127.0.0.1:7888/api/";
    private const string DefaultProbeVideoUrl = "https://www.youtube.com/watch?v=SK0bkQXyTj8";
    private const string DefaultLastGoodNodePath = "/home/ubuntu/ewing/SentenceStudio/.youtube-last-good-node";
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/135.0.0.0 Safari/537.36";

    private static readonly string[] PreferredSelectors =
    [
        "GLOBAL",
        "\U0001F3ACYoutube",
        "\U0001F530\u56FD\u5916\u6D41\u91CF",
        "\U0001F3AC\u56FD\u5916\u5A92\u4F53",
        "\U0001F3ACNetflix"
    ];

    private static readonly HashSet<string> GroupTypes =
    [
        "Selector",
        "URLTest",
        "Fallback",
        "LoadBalance",
        "Direct",
        "Reject"
    ];

    private readonly ILogger<ClashProxyService>? _logger;
    private readonly string _controllerBaseUrl;
    private readonly string _lastGoodNodePath;
    private readonly string _probeVideoUrl;
    private readonly SemaphoreSlim _repairLock = new(1, 1);

    public ClashProxyService(
        ILogger<ClashProxyService>? logger = null,
        IConfiguration? configuration = null)
    {
        _logger = logger;

        var configuredBaseUrl =
            configuration?["Clash:ControllerBaseUrl"] ??
            Environment.GetEnvironmentVariable("CLASH_CONTROLLER_BASE_URL") ??
            DefaultControllerBaseUrl;
        _controllerBaseUrl = configuredBaseUrl.TrimEnd('/') + "/";

        _lastGoodNodePath =
            configuration?["Clash:LastGoodNodePath"] ??
            Environment.GetEnvironmentVariable("CLASH_LAST_GOOD_NODE_PATH") ??
            DefaultLastGoodNodePath;

        _probeVideoUrl =
            configuration?["Clash:YouTubeProbeVideoUrl"] ??
            Environment.GetEnvironmentVariable("CLASH_YOUTUBE_PROBE_VIDEO_URL") ??
            DefaultProbeVideoUrl;
    }

    public async Task<bool> TrySwitchToHealthyYouTubeNodeAsync(
        string? requestedVideoUrl = null,
        CancellationToken cancellationToken = default)
    {
        await _repairLock.WaitAsync(cancellationToken);

        try
        {
            using var controllerClient = CreateControllerClient();
            using var response = await controllerClient.GetAsync("proxies", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning(
                    "Clash controller probe failed with status {StatusCode}",
                    response.StatusCode);
                return false;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (!document.RootElement.TryGetProperty("proxies", out var proxiesElement))
            {
                return false;
            }

            var candidates = GetCandidateNodes(proxiesElement);
            if (candidates.Count == 0)
            {
                _logger?.LogWarning("No Clash candidate nodes were found for YouTube recovery.");
                return false;
            }

            var currentNode = GetCurrentNode(proxiesElement);
            var lastGoodNode = TryReadLastGoodNode();
            var orderedCandidates = candidates
                .OrderBy(name => string.Equals(name, lastGoodNode, StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(name => string.Equals(name, currentNode, StringComparison.Ordinal) ? 1 : 0)
                .ToList();

            foreach (var candidate in orderedCandidates)
            {
                if (!await TrySelectNodeAsync(controllerClient, proxiesElement, candidate, cancellationToken))
                {
                    continue;
                }

                if (await ProbeYouTubeThroughCurrentProxyAsync(requestedVideoUrl, cancellationToken) ||
                    await ProbeYouTubeThroughCurrentProxyAsync(_probeVideoUrl, cancellationToken))
                {
                    TryWriteLastGoodNode(candidate);
                    _logger?.LogInformation(
                        "Switched Clash YouTube traffic to healthy node {Node}",
                        candidate);
                    return true;
                }
            }

            _logger?.LogWarning("No healthy Clash node was found for YouTube recovery.");
            return false;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed while attempting Clash YouTube proxy recovery.");
            return false;
        }
        finally
        {
            _repairLock.Release();
        }
    }

    private async Task<bool> TrySelectNodeAsync(
        HttpClient controllerClient,
        JsonElement proxiesElement,
        string nodeName,
        CancellationToken cancellationToken)
    {
        var switched = false;

        foreach (var selector in PreferredSelectors)
        {
            if (!SelectorContainsNode(proxiesElement, selector, nodeName))
            {
                continue;
            }

            using var content = new StringContent(
                JsonSerializer.Serialize(new { name = nodeName }),
                Encoding.UTF8,
                "application/json");

            using var response = await controllerClient.PutAsync(
                $"proxies/{Uri.EscapeDataString(selector)}",
                content,
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                switched = true;
            }
        }

        return switched;
    }

    private static bool SelectorContainsNode(
        JsonElement proxiesElement,
        string selectorName,
        string nodeName)
    {
        if (!proxiesElement.TryGetProperty(selectorName, out var selectorElement))
        {
            return false;
        }

        if (!selectorElement.TryGetProperty("all", out var allElement) ||
            allElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in allElement.EnumerateArray())
        {
            if (string.Equals(item.GetString(), nodeName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> GetCandidateNodes(JsonElement proxiesElement)
    {
        var selectorName = proxiesElement.TryGetProperty("\U0001F3ACYoutube", out _)
            ? "\U0001F3ACYoutube"
            : "GLOBAL";

        if (!proxiesElement.TryGetProperty(selectorName, out var selectorElement) ||
            !selectorElement.TryGetProperty("all", out var allElement) ||
            allElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var candidates = new List<string>();
        foreach (var item in allElement.EnumerateArray())
        {
            var name = item.GetString();
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (!proxiesElement.TryGetProperty(name, out var proxyElement))
            {
                continue;
            }

            var proxyType = proxyElement.TryGetProperty("type", out var typeElement)
                ? typeElement.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(proxyType) || GroupTypes.Contains(proxyType))
            {
                continue;
            }

            candidates.Add(name);
        }

        return candidates;
    }

    private static string? GetCurrentNode(JsonElement proxiesElement)
    {
        foreach (var selector in PreferredSelectors)
        {
            if (!proxiesElement.TryGetProperty(selector, out var selectorElement))
            {
                continue;
            }

            if (selectorElement.TryGetProperty("now", out var nowElement))
            {
                var current = nowElement.GetString();
                if (!string.IsNullOrWhiteSpace(current))
                {
                    return current;
                }
            }
        }

        return null;
    }

    private string? TryReadLastGoodNode()
    {
        try
        {
            if (!File.Exists(_lastGoodNodePath))
            {
                return null;
            }

            var value = File.ReadAllText(_lastGoodNodePath).Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to read last known healthy Clash node.");
            return null;
        }
    }

    private void TryWriteLastGoodNode(string nodeName)
    {
        try
        {
            var directory = Path.GetDirectoryName(_lastGoodNodePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_lastGoodNodePath, nodeName + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to persist last known healthy Clash node {Node}", nodeName);
        }
    }

    private async Task<bool> ProbeYouTubeThroughCurrentProxyAsync(
        string? videoUrl,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(videoUrl))
        {
            return false;
        }

        VideoId videoId;
        try
        {
            videoId = VideoId.Parse(videoUrl);
        }
        catch
        {
            return false;
        }

        try
        {
            using var httpClient = CreateYouTubeProbeClient();
            var youtubeClient = new YoutubeClient(httpClient);
            _ = await youtubeClient.Videos.GetAsync(videoId, cancellationToken);
            var manifest = await youtubeClient.Videos.ClosedCaptions.GetManifestAsync(videoId, cancellationToken);
            if (manifest.Tracks.Count == 0)
            {
                return false;
            }

            var captions = await youtubeClient.Videos.ClosedCaptions.GetAsync(
                manifest.Tracks[0],
                cancellationToken);

            return captions.Captions.Count > 0;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "YouTube proxy probe failed for {VideoUrl}", videoUrl);
            return false;
        }
    }

    private HttpClient CreateControllerClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri(_controllerBaseUrl),
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    private static HttpClient CreateYouTubeProbeClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip |
                                     DecompressionMethods.Deflate |
                                     DecompressionMethods.Brotli
        };

        var httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
        httpClient.DefaultRequestHeaders.Accept.ParseAdd(
            "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
        httpClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        httpClient.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue
        {
            NoCache = true
        };

        return httpClient;
    }
}
