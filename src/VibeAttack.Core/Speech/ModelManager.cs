using System.Formats.Tar;
using System.Security.Cryptography;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;

namespace VibeAttack.Core.Speech;

public sealed record ModelDownloadProgress(long BytesReceived, long? TotalBytes, string Stage);

public sealed record ModelFiles(
    string EncoderPath,
    string DecoderPath,
    string JoinerPath,
    string TokensPath,
    string? BpeModelPath);

public sealed class ModelManager
{
    public const string DefaultModelName = "sherpa-onnx-streaming-zipformer-en-2023-06-26";
    public const string DefaultModelUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-streaming-zipformer-en-2023-06-26.tar.bz2";
    public const string DefaultModelSha256 =
        "639e25b578e9e997131402199419c13a941f8e4e198e2da1ce57dbf5cf401282";

    public bool IsModelInstalled(string modelDir) => ResolveModelFiles(modelDir) is not null;

    public ModelFiles? ResolveModelFiles(string modelDir)
    {
        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
        {
            return null;
        }

        var encoder = FindModelFile(modelDir, "encoder");
        var decoder = FindModelFile(modelDir, "decoder");
        var joiner = FindModelFile(modelDir, "joiner");
        var tokens = Path.Combine(modelDir, "tokens.txt");

        if (encoder is null || decoder is null || joiner is null || !File.Exists(tokens))
        {
            return null;
        }

        var bpeCandidate = Path.Combine(modelDir, "bpe.model");
        var bpePath = File.Exists(bpeCandidate) ? bpeCandidate : null;

        return new ModelFiles(encoder, decoder, joiner, tokens, bpePath);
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

        Directory.CreateDirectory(modelsDir);

        var tempArchivePath = Path.Combine(modelsDir, $".{DefaultModelName}.{Guid.NewGuid():N}.tar.bz2.tmp");
        try
        {
            progress?.Report(new ModelDownloadProgress(0, null, "Downloading speech model"));
            await DownloadFileAsync(DefaultModelUrl, tempArchivePath, progress, ct).ConfigureAwait(false);

            progress?.Report(new ModelDownloadProgress(0, null, "Verifying SHA-256 checksum"));
            var actualHash = await ComputeSha256Async(tempArchivePath, ct).ConfigureAwait(false);
            if (!string.Equals(actualHash, DefaultModelSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Model archive SHA-256 mismatch. Expected {DefaultModelSha256}, got {actualHash}.");
            }

            progress?.Report(new ModelDownloadProgress(0, null, "Extracting speech model"));
            await Task.Run(() => ExtractTarBz2Safely(tempArchivePath, modelsDir, ct), ct).ConfigureAwait(false);

            var installedDir = Path.Combine(modelsDir, DefaultModelName);
            PruneUnusedFp32Models(installedDir);
            BpeVocabExporter.EnsureBpeVocab(
                Path.Combine(installedDir, "bpe.model"),
                Path.Combine(installedDir, "bpe.vocab"));

            if (!IsModelInstalled(installedDir))
            {
                throw new InvalidDataException(
                    $"Model extraction finished but required files were not found in '{installedDir}'.");
            }

            progress?.Report(new ModelDownloadProgress(1, 1, "Installed"));
        }
        finally
        {
            if (File.Exists(tempArchivePath))
            {
                try
                {
                    File.Delete(tempArchivePath);
                }
                catch
                {
                    // Best-effort cleanup of temporary archive.
                }
            }
        }
    }

    private static string? FindModelFile(string modelDir, string prefix)
    {
        var files = Directory.EnumerateFiles(modelDir, $"{prefix}*.onnx", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var int8 = files.FirstOrDefault(p => p.EndsWith(".int8.onnx", StringComparison.OrdinalIgnoreCase));
        if (int8 is not null)
        {
            return int8;
        }

        return files.FirstOrDefault();
    }

    private static async Task DownloadFileAsync(
        string url,
        string destinationPath,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken ct)
    {
        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(15)
        };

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
                progress?.Report(new ModelDownloadProgress(totalRead, totalBytes, "Downloading speech model"));
            }
        }

        progress?.Report(new ModelDownloadProgress(totalRead, totalBytes, "Downloading speech model"));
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

    internal static void ExtractTarBz2Safely(string archivePath, string destinationDir, CancellationToken ct = default)
    {
        var rootFull = Path.GetFullPath(destinationDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = rootFull + Path.DirectorySeparatorChar;
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        using var fileStream = File.OpenRead(archivePath);
        using var bz2Stream = BZip2Stream.Create(fileStream, CompressionMode.Decompress, decompressConcatenated: false);
        using var reader = new TarReader(bz2Stream, leaveOpen: false);

        TarEntry? entry;
        while ((entry = reader.GetNextEntry(copyData: false)) is not null)
        {
            ct.ThrowIfCancellationRequested();

            var key = entry.Name;
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            var normalizedKey = key.Replace('\\', '/');
            if (normalizedKey.StartsWith('/') || normalizedKey.Contains(':'))
            {
                throw new InvalidDataException($"Archive contains unsafe absolute entry path: '{key}'.");
            }

            var rawSegments = normalizedKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (rawSegments.Any(s => s == ".."))
            {
                throw new InvalidDataException($"Archive contains unsafe path traversal entry: '{key}'.");
            }

            var segments = rawSegments.Where(s => s != ".").ToArray();
            if (segments.Length == 0)
            {
                continue;
            }

            var relativePath = string.Join(Path.DirectorySeparatorChar, segments);
            var destPath = Path.GetFullPath(Path.Combine(rootFull, relativePath));
            if (!destPath.StartsWith(rootPrefix, pathComparison))
            {
                throw new InvalidDataException($"Archive entry escapes destination directory: '{key}'.");
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            // Extract regular files only; skip symlinks, hard links, PAX headers, FIFOs, etc.
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                continue;
            }

            var parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            using var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
            if (entry.DataStream is not null)
            {
                entry.DataStream.CopyTo(outStream);
            }
        }
    }

    private static void PruneUnusedFp32Models(string modelDir)
    {
        if (!Directory.Exists(modelDir))
        {
            return;
        }

        foreach (var prefix in new[] { "encoder", "decoder", "joiner" })
        {
            var files = Directory.EnumerateFiles(modelDir, $"{prefix}*.onnx", SearchOption.TopDirectoryOnly).ToList();
            var hasInt8 = files.Any(f => f.EndsWith(".int8.onnx", StringComparison.OrdinalIgnoreCase));
            if (!hasInt8)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (file.EndsWith(".int8.onnx", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var int8Sibling = Path.Combine(
                    modelDir,
                    Path.GetFileNameWithoutExtension(file) + ".int8.onnx");
                if (File.Exists(int8Sibling))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // Non-fatal cleanup failure.
                    }
                }
            }
        }
    }
}
