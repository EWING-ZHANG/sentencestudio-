using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SentenceStudio.Abstractions;

namespace SentenceStudio.Api.Services;

public sealed class EdgeTtsSpeechSynthesizer
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<EdgeTtsSpeechSynthesizer> _logger;
    private readonly string _cacheDirectory;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _synthesisLocks =
        new(StringComparer.Ordinal);

    public EdgeTtsSpeechSynthesizer(
        IConfiguration configuration,
        ILogger<EdgeTtsSpeechSynthesizer> logger,
        IFileSystemService fileSystem)
    {
        _configuration = configuration;
        _logger = logger;
        _cacheDirectory = Path.Combine(fileSystem.AppDataDirectory, "edge-tts-cache");
        Directory.CreateDirectory(_cacheDirectory);
    }

    public async Task<EdgeTtsSynthesisResult?> SynthesizeAsync(
        string text,
        string voiceId,
        float speed,
        bool includeSubtitles,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var cacheKey = ComputeCacheKey(text, voiceId, speed);
        var cachedResult = await TryLoadCachedSynthesisAsync(cacheKey, includeSubtitles, cancellationToken);
        if (cachedResult is not null)
        {
            return cachedResult;
        }

        var synthesisLock = _synthesisLocks.GetOrAdd(cacheKey, static _ => new SemaphoreSlim(1, 1));
        await synthesisLock.WaitAsync(cancellationToken);
        try
        {
            cachedResult = await TryLoadCachedSynthesisAsync(cacheKey, includeSubtitles, cancellationToken);
            if (cachedResult is not null)
            {
                return cachedResult;
            }

            var pythonExecutable = ResolvePythonExecutable();
            var tempDirectory = Path.Combine(Path.GetTempPath(), "sentencestudio-edge-tts", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);

            var inputPath = Path.Combine(tempDirectory, "input.txt");
            var audioPath = Path.Combine(tempDirectory, "output.mp3");
            var subtitlesPath = Path.Combine(tempDirectory, "output.vtt");

            try
            {
                await File.WriteAllTextAsync(inputPath, text, cancellationToken);

                var startInfo = new ProcessStartInfo
                {
                    FileName = pythonExecutable,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                startInfo.ArgumentList.Add("-m");
                startInfo.ArgumentList.Add("edge_tts");
                startInfo.ArgumentList.Add("-f");
                startInfo.ArgumentList.Add(inputPath);
                startInfo.ArgumentList.Add("-v");
                startInfo.ArgumentList.Add(voiceId);
                startInfo.ArgumentList.Add("--rate");
                startInfo.ArgumentList.Add(ToEdgeRate(speed));
                startInfo.ArgumentList.Add("--write-media");
                startInfo.ArgumentList.Add(audioPath);

                if (includeSubtitles)
                {
                    startInfo.ArgumentList.Add("--write-subtitles");
                    startInfo.ArgumentList.Add(subtitlesPath);
                }

                using var process = new Process { StartInfo = startInfo };
                process.Start();

                var stdOutTask = process.StandardOutput.ReadToEndAsync();
                var stdErrTask = process.StandardError.ReadToEndAsync();

                await process.WaitForExitAsync(cancellationToken);

                var stdOut = await stdOutTask;
                var stdErr = await stdErrTask;

                if (process.ExitCode != 0)
                {
                    _logger.LogError(
                        "edge-tts exited with code {ExitCode}. StdOut: {StdOut}. StdErr: {StdErr}",
                        process.ExitCode,
                        stdOut,
                        stdErr);
                    return null;
                }

                if (!File.Exists(audioPath))
                {
                    _logger.LogError("edge-tts completed without producing audio for voice {VoiceId}", voiceId);
                    return null;
                }

                var audioBytes = await File.ReadAllBytesAsync(audioPath, cancellationToken);
                var subtitlesVtt = includeSubtitles && File.Exists(subtitlesPath)
                    ? await File.ReadAllTextAsync(subtitlesPath, cancellationToken)
                    : null;

                await CacheSynthesisAsync(cacheKey, audioBytes, subtitlesVtt, cancellationToken);
                return new EdgeTtsSynthesisResult(audioBytes, subtitlesVtt);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("edge-tts synthesis was canceled for voice {VoiceId}", voiceId);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "edge-tts synthesis failed for voice {VoiceId}", voiceId);
                return null;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDirectory))
                    {
                        Directory.Delete(tempDirectory, recursive: true);
                    }
                }
                catch (Exception cleanupEx)
                {
                    _logger.LogDebug(cleanupEx, "Failed to clean up temporary edge-tts directory {TempDirectory}", tempDirectory);
                }
            }
        }
        finally
        {
            synthesisLock.Release();
        }
    }

    private async Task<EdgeTtsSynthesisResult?> TryLoadCachedSynthesisAsync(
        string cacheKey,
        bool includeSubtitles,
        CancellationToken cancellationToken)
    {
        var audioCachePath = Path.Combine(_cacheDirectory, $"{cacheKey}.mp3");
        var subtitlesCachePath = Path.Combine(_cacheDirectory, $"{cacheKey}.vtt");

        if (!File.Exists(audioCachePath))
        {
            return null;
        }

        if (includeSubtitles && !File.Exists(subtitlesCachePath))
        {
            return null;
        }

        try
        {
            var audioBytes = await File.ReadAllBytesAsync(audioCachePath, cancellationToken);
            var subtitlesVtt = includeSubtitles && File.Exists(subtitlesCachePath)
                ? await File.ReadAllTextAsync(subtitlesCachePath, cancellationToken)
                : null;

            _logger.LogDebug("edge-tts cache hit for key {CacheKey}", cacheKey);
            return new EdgeTtsSynthesisResult(audioBytes, subtitlesVtt);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read cached edge-tts synthesis for key {CacheKey}", cacheKey);
            return null;
        }
    }

    private async Task CacheSynthesisAsync(
        string cacheKey,
        byte[] audioBytes,
        string? subtitlesVtt,
        CancellationToken cancellationToken)
    {
        var audioCachePath = Path.Combine(_cacheDirectory, $"{cacheKey}.mp3");
        var subtitlesCachePath = Path.Combine(_cacheDirectory, $"{cacheKey}.vtt");

        try
        {
            await File.WriteAllBytesAsync(audioCachePath, audioBytes, cancellationToken);
            if (!string.IsNullOrWhiteSpace(subtitlesVtt))
            {
                await File.WriteAllTextAsync(subtitlesCachePath, subtitlesVtt, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to cache edge-tts synthesis for key {CacheKey}", cacheKey);
        }
    }

    private static string ComputeCacheKey(string text, string voiceId, float speed)
    {
        var keyMaterial = $"{voiceId}|{speed.ToString("F2", CultureInfo.InvariantCulture)}|{text}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private string ResolvePythonExecutable()
    {
        var configured = _configuration["Speech:EdgeTts:PythonExecutable"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        foreach (var candidate in GetBundledPythonCandidates())
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "python" : "python3";
    }

    private static IEnumerable<string> GetBundledPythonCandidates()
    {
        var executableName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "python.exe" : "python";
        var venvDirectory = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? Path.Combine(".venv-edge", "Scripts", executableName)
            : Path.Combine(".venv-edge", "bin", executableName);

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directoriesToProbe = new List<string>
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory
        };

        foreach (var seedDirectory in directoriesToProbe.Where(static path => !string.IsNullOrWhiteSpace(path)))
        {
            var current = new DirectoryInfo(seedDirectory);
            while (current is not null && visited.Add(current.FullName))
            {
                yield return Path.Combine(current.FullName, venvDirectory);
                current = current.Parent;
            }
        }
    }

    private static string ToEdgeRate(float speed)
    {
        var clamped = Math.Clamp(speed, 0.5f, 2.0f);
        var percentage = (int)Math.Round((clamped - 1.0f) * 100.0f, MidpointRounding.AwayFromZero);
        return percentage >= 0 ? $"+{percentage}%" : $"{percentage}%";
    }
}

public sealed record EdgeTtsSynthesisResult(byte[] AudioBytes, string? SubtitlesVtt);

