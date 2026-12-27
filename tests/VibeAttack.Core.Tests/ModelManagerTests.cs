using System.Formats.Tar;
using System.Text;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using VibeAttack.Core.Speech;
using Xunit;

namespace VibeAttack.Core.Tests;

public sealed class ModelManagerTests
{
    [Fact]
    public void ExtractTarBz2Safely_ValidArchive_ExtractsDirectoriesAndFiles()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var archivePath = Path.Combine(tempRoot, "valid.tar.bz2");
            var extractDir = Path.Combine(tempRoot, "out");
            Directory.CreateDirectory(extractDir);

            WriteTarBz2(archivePath, writer =>
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "./"));
                writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "model/sub/"));

                var textBytes = Encoding.UTF8.GetBytes("hello zipformer\n");
                var textEntry = new PaxTarEntry(TarEntryType.RegularFile, "model/sub/tokens.txt")
                {
                    DataStream = new MemoryStream(textBytes)
                };
                writer.WriteEntry(textEntry);

                var emptyEntry = new PaxTarEntry(TarEntryType.RegularFile, "model/empty.txt")
                {
                    DataStream = new MemoryStream()
                };
                writer.WriteEntry(emptyEntry);
            });

            ModelManager.ExtractTarBz2Safely(archivePath, extractDir);

            var tokensPath = Path.Combine(extractDir, "model", "sub", "tokens.txt");
            var emptyPath = Path.Combine(extractDir, "model", "empty.txt");
            Assert.True(File.Exists(tokensPath));
            Assert.Equal("hello zipformer\n", File.ReadAllText(tokensPath));
            Assert.True(File.Exists(emptyPath));
            Assert.Equal(0, new FileInfo(emptyPath).Length);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void ExtractTarBz2Safely_PathTraversal_ThrowsInvalidDataException()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var archivePath = Path.Combine(tempRoot, "traversal.tar.bz2");
            var extractDir = Path.Combine(tempRoot, "out");
            Directory.CreateDirectory(extractDir);

            WriteTarBz2(archivePath, writer =>
            {
                var entry = new PaxTarEntry(TarEntryType.RegularFile, "../escape.txt")
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes("nope"))
                };
                writer.WriteEntry(entry);
            });

            Assert.Throws<InvalidDataException>(() => ModelManager.ExtractTarBz2Safely(archivePath, extractDir));
            Assert.False(File.Exists(Path.Combine(tempRoot, "escape.txt")));
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void ExtractTarBz2Safely_AbsolutePath_ThrowsInvalidDataException()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var archivePath = Path.Combine(tempRoot, "absolute.tar.bz2");
            var extractDir = Path.Combine(tempRoot, "out");
            Directory.CreateDirectory(extractDir);

            WriteTarBz2(archivePath, writer =>
            {
                var entry = new PaxTarEntry(TarEntryType.RegularFile, "/etc/passwd")
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes("nope"))
                };
                writer.WriteEntry(entry);
            });

            Assert.Throws<InvalidDataException>(() => ModelManager.ExtractTarBz2Safely(archivePath, extractDir));
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void ExtractTarBz2Safely_SymlinkEntry_IsSkippedSafely()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var archivePath = Path.Combine(tempRoot, "symlink.tar.bz2");
            var extractDir = Path.Combine(tempRoot, "out");
            Directory.CreateDirectory(extractDir);

            WriteTarBz2(archivePath, writer =>
            {
                var linkEntry = new PaxTarEntry(TarEntryType.SymbolicLink, "model/link.txt")
                {
                    LinkName = "/etc/passwd"
                };
                writer.WriteEntry(linkEntry);

                var okEntry = new PaxTarEntry(TarEntryType.RegularFile, "model/ok.txt")
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes("safe"))
                };
                writer.WriteEntry(okEntry);
            });

            ModelManager.ExtractTarBz2Safely(archivePath, extractDir);

            Assert.False(File.Exists(Path.Combine(extractDir, "model", "link.txt")));
            Assert.True(File.Exists(Path.Combine(extractDir, "model", "ok.txt")));
            Assert.Equal("safe", File.ReadAllText(Path.Combine(extractDir, "model", "ok.txt")));
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    private static void WriteTarBz2(string archivePath, Action<TarWriter> populate)
    {
        using var fileStream = File.Create(archivePath);
        using var bz2Stream = BZip2Stream.Create(fileStream, CompressionMode.Compress, decompressConcatenated: false);
        using var writer = new TarWriter(bz2Stream, TarEntryFormat.Pax, leaveOpen: false);
        populate(writer);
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
