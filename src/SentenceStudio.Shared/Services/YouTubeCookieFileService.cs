using Microsoft.Extensions.Configuration;
using System.Text;

namespace SentenceStudio.Services;

public sealed record YouTubeCookieFileStatus(
    string Path,
    bool Exists,
    int UsableCookieCount,
    DateTimeOffset? LastModifiedUtc);

public sealed class YouTubeCookieFileService
{
    private readonly string _cookieFilePath;

    public YouTubeCookieFileService(IConfiguration? configuration = null)
    {
        _cookieFilePath = YouTubeClientFactory.ResolveCookieFilePath(configuration);
    }

    public string CookieFilePath => _cookieFilePath;

    public Task<YouTubeCookieFileStatus> GetStatusAsync()
    {
        var info = File.Exists(_cookieFilePath) ? new FileInfo(_cookieFilePath) : null;
        var cookies = YouTubeClientFactory.LoadCookiesFromPath(_cookieFilePath);

        return Task.FromResult(new YouTubeCookieFileStatus(
            _cookieFilePath,
            info is not null,
            cookies.Count,
            info is null ? null : new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
    }

    public async Task SaveAsync(string cookieText, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(cookieText))
        {
            throw new InvalidOperationException("Paste the full cookies.txt contents before saving.");
        }

        var directory = Path.GetDirectoryName(_cookieFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var normalizedText = NormalizeCookieText(cookieText);
        await File.WriteAllTextAsync(_cookieFilePath, normalizedText, cancellationToken);

        var cookies = YouTubeClientFactory.LoadCookiesFromPath(_cookieFilePath);
        if (cookies.Count == 0)
        {
            File.Delete(_cookieFilePath);
            throw new InvalidOperationException(
                "No usable YouTube cookies were detected. Paste a Netscape-format cookies.txt exported from a signed-in browser.");
        }
    }

    public Task DeleteAsync()
    {
        if (File.Exists(_cookieFilePath))
        {
            File.Delete(_cookieFilePath);
        }

        return Task.CompletedTask;
    }

    private static string NormalizeCookieText(string cookieText)
    {
        var normalized = cookieText
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();

        if (LooksLikeNetscapeCookieFile(normalized))
        {
            return normalized + "\n";
        }

        var converted = TryConvertCookieHeaderToNetscape(normalized);
        return converted is not null
            ? converted
            : normalized + "\n";
    }

    private static bool LooksLikeNetscapeCookieFile(string text)
    {
        var lines = text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length == 0)
        {
            return false;
        }

        if (lines[0].StartsWith("# Netscape HTTP Cookie File", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return lines.Any(line =>
            line.StartsWith("#HttpOnly_", StringComparison.Ordinal) ||
            line.Split('\t').Length >= 7);
    }

    private static string? TryConvertCookieHeaderToNetscape(string text)
    {
        var cookieHeader = text;
        if (cookieHeader.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
        {
            cookieHeader = cookieHeader["Cookie:".Length..].Trim();
        }

        if (!cookieHeader.Contains('='))
        {
            return null;
        }

        var segments = cookieHeader
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length == 0 || segments.Any(segment => !segment.Contains('=')))
        {
            return null;
        }

        var builder = new StringBuilder();
        builder.AppendLine("# Netscape HTTP Cookie File");
        builder.AppendLine();

        foreach (var segment in segments)
        {
            var separatorIndex = segment.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            var name = segment[..separatorIndex].Trim();
            var value = segment[(separatorIndex + 1)..].Trim();

            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            builder
                .Append(".youtube.com\tTRUE\t/\tTRUE\t0\t")
                .Append(name)
                .Append('\t')
                .AppendLine(value);
        }

        return builder.Length > "# Netscape HTTP Cookie File\n\n".Length
            ? builder.ToString()
            : null;
    }
}
