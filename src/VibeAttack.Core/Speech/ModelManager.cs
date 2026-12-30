using System.IO.Compression;
using System.Security.Cryptography;

namespace VibeAttack.Core.Speech;

public sealed record ModelDownloadProgress(long BytesReceived, long? TotalBytes, string Stage);

public sealed record ModelFiles(string AsrModelPath, string VadModelPath);

public sealed class ModelManager
{
    public const string LegacySherpaModelName = "sherpa-onnx-streaming-zipformer-en-2023-06-26";
    public const string DefaultModelName = "tinyasr-en-ru-uk";
    public const string DefaultAsrFileName = "en-ru-uk.tzf";
    public const string DefaultVadFileName = "silero_vad.onnx";

    private const string HfRevision = "0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239";

    public const string DefaultAsrUrl =
        $"https://huggingface.co/TelegramMessenger/TinyASR/resolve/{HfRevision}/models/en-ru-uk.tzf.gz";
    public const string DefaultAsrSha256 =
        "5215d4e6c90b9c119f1267862d83833ba5b6ea9c28c5df4ebefe4265e26f2f53";

    public const string DefaultVadUrl =
        $"https://huggingface.co/TelegramMessenger/TinyASR/resolve/{HfRevision}/models/silero_vad.onnx.gz";
    public const string DefaultVadSha256 =
        "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13";

    public bool IsModelInstalled(string modelDir) => ResolveModelFiles(modelDir) is not null;

    public ModelFiles? ResolveModelFiles(string modelDir)
    {
        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
        {
            return null;
        }

        var asrPath = FindFile(modelDir, DefaultAsrFileName, "*.tzf");
        var vadPath = FindFile(modelDir, DefaultVadFileName, "*vad*.onnx");

        if (asrPath is null || vadPath is null)
        {
            return null;
        }

        try
        {
            if (new FileInfo(asrPath).Length <= 0 || new FileInfo(vadPath).Length <= 0)
            {
                return null;
            }
        }
        catch
        {
            return null;
        }

        return new ModelFiles(asrPath, vadPath);
    }

    public async Task DownloadAndInstallAsync(
        string modelsDir,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelsDir))
        {
            throw new ArgumentException("Models directory must not be empty.", nameof(modelsDir));
        }

        var installedDir = Path.Combine(modelsDir, DefaultModelName);
        Directory.CreateDirectory(installedDir);

        var tempAsrGz = Path.Combine(installedDir, $".{DefaultAsrFileName}.{Guid.NewGuid():N}.gz.tmp");
        var tempVadGz = Path.Combine(installedDir, $".{DefaultVadFileName}.{Guid.NewGuid():N}.gz.tmp");
        try
        {
            using var http = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(15)
            };

            await DownloadVerifyAndExtractAsync(
                http,
                DefaultAsrUrl,
                DefaultAsrSha256,
                tempAsrGz,
                Path.Combine(installedDir, DefaultAsrFileName),
                "Downloading TinyASR model",
                "Verifying TinyASR checksum",
                "Extracting TinyASR model",
                progress,
                ct).ConfigureAwait(false);

            await DownloadVerifyAndExtractAsync(
                http,
                DefaultVadUrl,
                DefaultVadSha256,
                tempVadGz,
                Path.Combine(installedDir, DefaultVadFileName),
                "Downloading Silero VAD",
                "Verifying Silero VAD checksum",
                "Extracting Silero VAD",
                progress,
                ct).ConfigureAwait(false);

            if (!IsModelInstalled(installedDir))
            {
                throw new InvalidDataException(
                    $"Model installation finished but required files were not found in '{installedDir}'.");
            }

            progress?.Report(new ModelDownloadProgress(1, 1, "Installed"));
        }
        finally
        {
            TryDelete(tempAsrGz);
            TryDelete(tempVadGz);
        }
    }

    internal static void DecompressGzipSafely(string gzPath, string destinationPath, CancellationToken ct = default)
    {
        var destDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        var tempOutputPath = destinationPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var input = new FileStream(gzPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920))
            using (var gzip = new GZipStream(input, CompressionMode.Decompress, leaveOpen: false))
            using (var output = new FileStream(tempOutputPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                }
            }

            File.Move(tempOutputPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempOutputPath);
            throw;
        }
    }

    private static async Task DownloadVerifyAndExtractAsync(
        HttpClient http,
        string url,
        string expectedSha256,
        string tempGzPath,
        string finalPath,
        string downloadStage,
        string verifyStage,
        string extractStage,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new ModelDownloadProgress(0, null, downloadStage));
        await DownloadFileAsync(http, url, tempGzPath, downloadStage, progress, ct).ConfigureAwait(false);

        progress?.Report(new ModelDownloadProgress(0, null, verifyStage));
        var actualHash = await ComputeSha256Async(tempGzPath, ct).ConfigureAwait(false);
        if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Checksum mismatch for '{Path.GetFileName(finalPath)}'. Expected {expectedSha256}, got {actualHash}.");
        }

        progress?.Report(new ModelDownloadProgress(0, null, extractStage));
        await Task.Run(() => DecompressGzipSafely(tempGzPath, finalPath, ct), ct).ConfigureAwait(false);
    }

    private static string? FindFile(string modelDir, string preferredName, string pattern)
    {
        var preferredPath = Path.Combine(modelDir, preferredName);
        if (File.Exists(preferredPath))
        {
            return preferredPath;
        }

        return Directory.EnumerateFiles(modelDir, pattern, SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destinationPath,
        string stage,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        var buffer = new byte[81920];
        long totalRead = 0;
        long lastReported = 0;
        const long reportInterval = 131072; // 128 KB

        while (true)
        {
            var read = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            totalRead += read;

            if (totalRead - lastReported >= reportInterval)
            {
                lastReported = totalRead;
                progress?.Report(new ModelDownloadProgress(totalRead, totalBytes, stage));
            }
        }

        progress?.Report(new ModelDownloadProgress(totalRead, totalBytes, stage));
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        var hashBytes = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
