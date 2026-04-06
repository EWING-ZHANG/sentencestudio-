using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using YoutubeExplode;
using YoutubeExplode.Videos;

namespace SentenceStudio.Services;

public sealed class YouTubeClientFactory
{
    public const string DefaultCookiePath = "/home/ubuntu/ewing/SentenceStudio/youtube-cookies.txt";
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/135.0.0.0 Safari/537.36";

    private readonly ILogger<YouTubeClientFactory>? _logger;
    private readonly string _cookieFilePath;

    public YouTubeClientFactory(
        ILogger<YouTubeClientFactory>? logger = null,
        IConfiguration? configuration = null)
    {
        _logger = logger;
        _cookieFilePath = ResolveCookieFilePath(configuration);
    }

    public YoutubeClient CreateClient()
        => CreateClient(useConfiguredCookies: true);

    public YoutubeClient CreateClient(bool useConfiguredCookies)
    {
        var cookies = useConfiguredCookies ? LoadCookies() : Array.Empty<Cookie>();
        var httpClient = CreateHttpClient(includeCookies: false, cookies);
        return cookies.Count > 0
            ? new YoutubeClient(httpClient, cookies)
            : new YoutubeClient(httpClient);
    }

    public bool HasConfiguredCookies()
        => LoadCookies().Count > 0;

    public async Task<string?> DescribeVideoAccessIssueAsync(
        string videoUrl,
        CancellationToken cancellationToken = default)
    {
        string videoId;
        try
        {
            videoId = VideoId.Parse(videoUrl).Value;
        }
        catch
        {
            return null;
        }

        var cookies = LoadCookies();
        using var httpClient = CreateHttpClient(includeCookies: true, cookies);

        var playability = await GetPlayabilityAsync(httpClient, videoId, cancellationToken);
        if (playability is not null)
        {
            if (string.Equals(playability.Status, "OK", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var reason = string.IsNullOrWhiteSpace(playability.Reason)
                ? $"YouTube returned {playability.Status} for this video."
                : $"{playability.Reason} ({playability.Status}).";

            if (string.Equals(playability.Status, "LOGIN_REQUIRED", StringComparison.OrdinalIgnoreCase))
            {
                return $"{reason} {BuildCookieGuidance()}";
            }

            return reason;
        }

        var exists = await VideoExistsAsync(httpClient, videoId, cancellationToken);
        if (exists == true)
        {
            return $"The video exists, but YouTube is blocking automated access. {BuildCookieGuidance()}";
        }

        if (exists == false)
        {
            return "The video is not publicly available.";
        }

        return null;
    }

    public async Task<string?> DescribeTranscriptAccessIssueAsync(
        string videoUrl,
        CancellationToken cancellationToken = default)
    {
        string videoId;
        try
        {
            videoId = VideoId.Parse(videoUrl).Value;
        }
        catch
        {
            return null;
        }

        var cookies = LoadCookies();
        using var httpClient = CreateHttpClient(includeCookies: true, cookies);

        var playability = await GetPlayabilityAsync(httpClient, videoId, cancellationToken);
        if (playability is not null &&
            string.Equals(playability.Status, "LOGIN_REQUIRED", StringComparison.OrdinalIgnoreCase))
        {
            var reason = string.IsNullOrWhiteSpace(playability.Reason)
                ? "YouTube requires a signed-in session for this video."
                : $"{playability.Reason} ({playability.Status}).";
            return $"{reason} {BuildCookieGuidance()}";
        }

        var html = await GetWatchHtmlAsync(httpClient, videoId, cancellationToken);
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var exposesTranscriptMetadata =
            html.Contains("\"captionTracks\":[", StringComparison.Ordinal) ||
            html.Contains("getTranscriptEndpoint", StringComparison.Ordinal) ||
            html.Contains("playerCaptionsTracklistRenderer", StringComparison.Ordinal);

        if (playability is not null &&
            string.Equals(playability.Status, "OK", StringComparison.OrdinalIgnoreCase) &&
            exposesTranscriptMetadata)
        {
            return "The video is available and YouTube is exposing transcript metadata, but transcript downloads are being blocked from the current server session. Refresh the signed-in cookies, switch to a cleaner YouTube proxy or residential IP, or paste the transcript manually in the Import page.";
        }

        if (exposesTranscriptMetadata)
        {
            return "YouTube is exposing transcript metadata for this video, but the transcript payload is still blocked from the current server session. Refresh the signed-in cookies or switch to a cleaner YouTube proxy.";
        }

        return playability is not null && !string.Equals(playability.Status, "OK", StringComparison.OrdinalIgnoreCase)
            ? (string.IsNullOrWhiteSpace(playability.Reason)
                ? $"YouTube returned {playability.Status} for this video."
                : $"{playability.Reason} ({playability.Status}).")
            : null;
    }

    private HttpClient CreateHttpClient(bool includeCookies, IReadOnlyList<Cookie> cookies)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip |
                                     DecompressionMethods.Deflate |
                                     DecompressionMethods.Brotli,
            UseCookies = includeCookies && cookies.Count > 0
        };

        if (handler.UseCookies)
        {
            var container = new CookieContainer();
            foreach (var cookie in cookies)
            {
                try
                {
                    container.Add(cookie);
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Skipping invalid YouTube cookie {Name}", cookie.Name);
                }
            }

            handler.CookieContainer = container;
        }

        var httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(30)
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

    private IReadOnlyList<Cookie> LoadCookies()
        => LoadCookiesFromPath(_cookieFilePath, _logger);

    public static IReadOnlyList<Cookie> LoadCookiesFromPath(
        string? cookieFilePath,
        ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(cookieFilePath))
        {
            return Array.Empty<Cookie>();
        }

        if (!File.Exists(cookieFilePath))
        {
            logger?.LogWarning(
                "YouTube cookie file was configured but not found at {Path}",
                cookieFilePath);
            return Array.Empty<Cookie>();
        }

        var cookies = new List<Cookie>();

        foreach (var rawLine in File.ReadLines(cookieFilePath))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            if (rawLine.StartsWith('#') && !rawLine.StartsWith("#HttpOnly_", StringComparison.Ordinal))
            {
                continue;
            }

            var line = rawLine.StartsWith("#HttpOnly_", StringComparison.Ordinal)
                ? rawLine["#HttpOnly_".Length..]
                : rawLine;

            var parts = line.Split('\t');
            if (parts.Length < 7)
            {
                continue;
            }

            var domain = parts[0].Trim();
            var path = string.IsNullOrWhiteSpace(parts[2]) ? "/" : parts[2].Trim();
            var secure = string.Equals(parts[3], "TRUE", StringComparison.OrdinalIgnoreCase);
            var name = parts[5].Trim();
            var value = parts[6].Trim();

            if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var cookie = new Cookie(name, value, path, domain)
            {
                Secure = secure,
                HttpOnly = rawLine.StartsWith("#HttpOnly_", StringComparison.Ordinal)
            };

            if (long.TryParse(parts[4], out var expiresAtUnixSeconds) && expiresAtUnixSeconds > 0)
            {
                var expiresAt = DateTimeOffset.FromUnixTimeSeconds(expiresAtUnixSeconds);
                if (expiresAt <= DateTimeOffset.UtcNow)
                {
                    continue;
                }

                cookie.Expires = expiresAt.UtcDateTime;
            }

            cookies.Add(cookie);
        }

        if (cookies.Count == 0)
        {
            logger?.LogWarning(
                "YouTube cookie file at {Path} did not yield any usable cookies",
                cookieFilePath);
        }
        else
        {
            logger?.LogInformation(
                "Loaded {Count} YouTube cookies from {Path}",
                cookies.Count,
                cookieFilePath);
        }

        return cookies;
    }

    public static string ResolveCookieFilePath(IConfiguration? configuration)
    {
        var candidates = new[]
        {
            configuration?["YouTube:CookieFilePath"],
            Environment.GetEnvironmentVariable("YouTube__CookieFilePath"),
            Environment.GetEnvironmentVariable("YOUTUBE_COOKIE_FILE_PATH"),
            Environment.GetEnvironmentVariable("YOUTUBE_COOKIE_PATH")
        };

        var configuredPath = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        return string.IsNullOrWhiteSpace(configuredPath) ? DefaultCookiePath : configuredPath;
    }

    private string BuildCookieGuidance()
    {
        var cookies = LoadCookies();
        var cookiePath = _cookieFilePath;

        return cookies.Count > 0
            ? $"Refresh the signed-in YouTube cookies file at '{cookiePath}' and try again."
            : $"Add a signed-in YouTube cookies.txt file at '{cookiePath}' and try again.";
    }

    private static async Task<bool?> VideoExistsAsync(
        HttpClient httpClient,
        string videoId,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync(
                $"https://www.youtube.com/oembed?url=https://www.youtube.com/watch?v={videoId}&format=json",
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            if (response.StatusCode == HttpStatusCode.NotFound ||
                response.StatusCode == HttpStatusCode.BadRequest)
            {
                return false;
            }
        }
        catch
        {
        }

        return null;
    }

    private static async Task<PlayabilityInfo?> GetPlayabilityAsync(
        HttpClient httpClient,
        string videoId,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync(
                $"https://www.youtube.com/watch?v={videoId}",
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var html = await response.Content.ReadAsStringAsync(cancellationToken);
            var playabilityIndex = html.IndexOf("\"playabilityStatus\":", StringComparison.Ordinal);
            if (playabilityIndex < 0)
            {
                return null;
            }

            var snippetLength = Math.Min(4096, html.Length - playabilityIndex);
            var snippet = html.Substring(playabilityIndex, snippetLength);

            var status = TryGetJsonFieldValue(snippet, "status");
            var reason = TryGetJsonFieldValue(snippet, "reason")
                         ?? TryGetNestedSimpleText(snippet, "reason");

            if (string.IsNullOrWhiteSpace(status))
            {
                return null;
            }

            return new PlayabilityInfo(status, reason);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> GetWatchHtmlAsync(
        HttpClient httpClient,
        string videoId,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.GetAsync(
                $"https://www.youtube.com/watch?v={videoId}",
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetJsonFieldValue(string source, string fieldName)
    {
        var match = Regex.Match(
            source,
            $"\\\"{Regex.Escape(fieldName)}\\\"\\s*:\\s*\\\"(?<value>(?:\\\\.|[^\\\"])*)\\\"",
            RegexOptions.Singleline);

        return match.Success
            ? Regex.Unescape(match.Groups["value"].Value)
            : null;
    }

    private static string? TryGetNestedSimpleText(string source, string fieldName)
    {
        var match = Regex.Match(
            source,
            $"\\\"{Regex.Escape(fieldName)}\\\"\\s*:\\s*\\{{.*?\\\"simpleText\\\"\\s*:\\s*\\\"(?<value>(?:\\\\.|[^\\\"])*)\\\"",
            RegexOptions.Singleline);

        return match.Success
            ? Regex.Unescape(match.Groups["value"].Value)
            : null;
    }

    private sealed record PlayabilityInfo(string Status, string? Reason);
}
