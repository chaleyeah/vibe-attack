using System.IO.Compression;
using System.Text;
using VibeAttack.Core.Speech;
using Xunit;

namespace VibeAttack.Core.Tests;

public sealed class ModelManagerTests
{
    [Fact]
    public void DecompressGzipSafely_ValidArchive_ExtractsExactBytes()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var gzPath = Path.Combine(tempRoot, "sample.tzf.gz");
            var destPath = Path.Combine(tempRoot, "out", "sample.tzf");
            var payload = Encoding.UTF8.GetBytes("TINYASR_TEST_PAYLOAD_" + new string('A', 4096));

            using (var output = File.Create(gzPath))
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: false))
            {
                gzip.Write(payload, 0, payload.Length);
            }

            ModelManager.DecompressGzipSafely(gzPath, destPath);

            Assert.True(File.Exists(destPath));
            Assert.Equal(payload, File.ReadAllBytes(destPath));
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void DecompressGzipSafely_CorruptedArchive_ThrowsInvalidDataException()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var gzPath = Path.Combine(tempRoot, "corrupt.gz");
            var destPath = Path.Combine(tempRoot, "out", "corrupt.bin");
            File.WriteAllBytes(gzPath, [0x01, 0x02, 0x03, 0x04, 0xFF, 0xFE]);

            Assert.Throws<InvalidDataException>(() => ModelManager.DecompressGzipSafely(gzPath, destPath));
            Assert.False(File.Exists(destPath));
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void ResolveModelFiles_RequiresBothAsrAndVadFiles()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var manager = new ModelManager();
            Assert.False(manager.IsModelInstalled(tempRoot));
            Assert.Null(manager.ResolveModelFiles(tempRoot));

            var asrPath = Path.Combine(tempRoot, ModelManager.DefaultAsrFileName);
            File.WriteAllBytes(asrPath, [1, 2, 3]);
            Assert.False(manager.IsModelInstalled(tempRoot));

            var vadPath = Path.Combine(tempRoot, ModelManager.DefaultVadFileName);
            File.WriteAllBytes(vadPath, [4, 5, 6]);
            Assert.True(manager.IsModelInstalled(tempRoot));

            var resolved = manager.ResolveModelFiles(tempRoot);
            Assert.NotNull(resolved);
            Assert.Equal(asrPath, resolved!.AsrModelPath);
            Assert.Equal(vadPath, resolved.VadModelPath);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vibe-attack-model-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
