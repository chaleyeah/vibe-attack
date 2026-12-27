using System.Diagnostics;
using System.Text;
using VibeAttack.Core.Paths;
using VibeAttack.Core.Profiles;
using VibeAttack.Core.Speech;
using Xunit;
using Xunit.Abstractions;

namespace VibeAttack.Core.Tests;

public class SherpaIntegrationTests(ITestOutputHelper output)
{
    private static string? ResolveTestModelDir()
    {
        var envDir = Environment.GetEnvironmentVariable("VIBE_ATTACK_TEST_MODEL_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
        {
            return envDir;
        }

        try
        {
            var repoModel = Path.Combine(ConfigAndProfileTests.FindRepoRoot(), "models", ModelManager.DefaultModelName);
            if (Directory.Exists(repoModel))
            {
                return repoModel;
            }
        }
        catch
        {
            // Ignore if repo root lookup fails in an isolated test host.
        }

        var homeCache = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "vibe-attack-models-cache",
            ModelManager.DefaultModelName);
        return Directory.Exists(homeCache) ? homeCache : null;
    }

    private static float[] ReadPcm16Wav(string wavPath, out int sampleRate)
    {
        using var fs = File.OpenRead(wavPath);
        using var br = new BinaryReader(fs);

        var riff = Encoding.ASCII.GetString(br.ReadBytes(4));
        Assert.Equal("RIFF", riff);
        br.ReadUInt32(); // file size
        var wave = Encoding.ASCII.GetString(br.ReadBytes(4));
        Assert.Equal("WAVE", wave);

        ushort audioFormat = 0;
        ushort channels = 0;
        ushort bitsPerSample = 0;
        sampleRate = 0;
        byte[]? dataBytes = null;

        while (fs.Position < fs.Length)
        {
            var chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
            var chunkSize = br.ReadUInt32();
            var nextChunkPos = fs.Position + chunkSize + (chunkSize % 2);

            if (chunkId == "fmt ")
            {
                audioFormat = br.ReadUInt16();
                channels = br.ReadUInt16();
                sampleRate = (int)br.ReadUInt32();
                br.ReadUInt32(); // byte rate
                br.ReadUInt16(); // block align
                bitsPerSample = br.ReadUInt16();
            }
            else if (chunkId == "data")
            {
                dataBytes = br.ReadBytes((int)chunkSize);
            }

            fs.Position = Math.Min(nextChunkPos, fs.Length);
        }

        Assert.Equal((ushort)1, audioFormat); // PCM
        Assert.Equal((ushort)16, bitsPerSample);
        Assert.True(channels >= 1);
        Assert.NotNull(dataBytes);

        int frameCount = dataBytes!.Length / (2 * channels);
        var samples = new float[frameCount];
        for (int i = 0; i < frameCount; i++)
        {
            float sum = 0f;
            for (int c = 0; c < channels; c++)
            {
                short s = BitConverter.ToInt16(dataBytes, (i * channels + c) * 2);
                sum += s / 32768f;
            }
            samples[i] = sum / channels;
        }
        return samples;
    }

    private static string? ReadExpectedTranscript(string transPath, string wavName)
    {
        if (!File.Exists(transPath)) return null;
        foreach (var line in File.ReadLines(transPath))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith(wavName + " ", StringComparison.OrdinalIgnoreCase))
                return trimmed[(wavName.Length + 1)..].Trim();
        }
        return null;
    }

    private static double WordOverlap(string expected, string actual)
    {
        var expWords = expected.ToUpperInvariant()
            .Split([' ', '\t', ',', '.', '!', '?', '-', '\''], StringSplitOptions.RemoveEmptyEntries);
        var actWords = new HashSet<string>(
            actual.ToUpperInvariant()
                .Split([' ', '\t', ',', '.', '!', '?', '-', '\''], StringSplitOptions.RemoveEmptyEntries));
        if (expWords.Length == 0) return 0;
        int hits = expWords.Count(w => actWords.Contains(w));
        return (double)hits / expWords.Length;
    }

    [Fact]
    public void SherpaSpeechEngine_TranscribesCachedTestWav_DefaultAndWithHd2Hotwords()
    {
        var modelDir = ResolveTestModelDir();
        if (modelDir is null)
        {
            output.WriteLine("SKIPPED: No test model directory found. Set VIBE_ATTACK_TEST_MODEL_DIR to run SherpaIntegrationTests.");
            return;
        }

        var wavPath = Path.Combine(modelDir, "test_wavs", "0.wav");
        var transPath = Path.Combine(modelDir, "test_wavs", "trans.txt");
        Assert.True(File.Exists(wavPath), $"Missing test wav: {wavPath}");

        var samples = ReadPcm16Wav(wavPath, out int sampleRate);
        Assert.Equal(16000, sampleRate);
        Assert.NotEmpty(samples);

        var expected = ReadExpectedTranscript(transPath, "0.wav") ?? string.Empty;
        output.WriteLine($"WAV 0.wav: {samples.Length} samples ({samples.Length / 16000.0:F2}s @ {sampleRate} Hz)");
        output.WriteLine($"Expected: \"{expected}\"");

        // 1. Default mode (no hotwords)
        using (var engine = new SherpaSpeechEngine())
        {
            var loadSw = Stopwatch.StartNew();
            engine.Load(modelDir);
            loadSw.Stop();

            var txSw = Stopwatch.StartNew();
            var actual = engine.TranscribeSamples(samples);
            txSw.Stop();

            var overlap = WordOverlap(expected, actual);
            output.WriteLine($"[Default] Load={loadSw.ElapsedMilliseconds}ms, Transcribe={txSw.ElapsedMilliseconds}ms, Overlap={overlap:P0}, Text=\"{actual}\"");

            Assert.False(string.IsNullOrWhiteSpace(actual));
            if (!string.IsNullOrEmpty(expected))
                Assert.True(overlap >= 0.60, $"Expected >= 60% word overlap. Expected='{expected}', Actual='{actual}'");
        }

        // 2. With HD2 hotword phrases
        var repoRoot = ConfigAndProfileTests.FindRepoRoot();
        var profileStore = new ProfileStore(new PortablePaths(repoRoot));
        var hd2 = profileStore.Load("hd2");
        var hotwords = hd2.AllCommands().Select(c => c.Phrase).Distinct().ToList();

        using (var engine = new SherpaSpeechEngine())
        {
            var loadSw = Stopwatch.StartNew();
            engine.Load(modelDir, hotwords);
            loadSw.Stop();

            Assert.True(engine.IsHotwordsActive, "Expected sherpa-onnx BPE hotwords to activate using exported bpe.vocab.");

            var txSw = Stopwatch.StartNew();
            var actual = engine.TranscribeSamples(samples);
            txSw.Stop();

            var overlap = WordOverlap(expected, actual);
            output.WriteLine($"[HD2 Hotwords ({hotwords.Count}), active={engine.IsHotwordsActive}] Load={loadSw.ElapsedMilliseconds}ms, Transcribe={txSw.ElapsedMilliseconds}ms, Overlap={overlap:P0}, Text=\"{actual}\"");

            Assert.False(string.IsNullOrWhiteSpace(actual));
            if (!string.IsNullOrEmpty(expected))
                Assert.True(overlap >= 0.60, $"Expected >= 60% word overlap with hotwords. Expected='{expected}', Actual='{actual}'");
        }
    }

    [Fact]
    public void BpeVocabExporter_ExportsValidTwoColumnVocabFromCachedModel()
    {
        var modelDir = ResolveTestModelDir();
        if (modelDir is null)
        {
            output.WriteLine("SKIPPED: No test model directory found. Set VIBE_ATTACK_TEST_MODEL_DIR to run BpeVocabExporter test.");
            return;
        }

        var bpeModel = Path.Combine(modelDir, "bpe.model");
        if (!File.Exists(bpeModel))
        {
            output.WriteLine($"SKIPPED: bpe.model not found in {modelDir}");
            return;
        }

        var tempVocab = Path.Combine(Path.GetTempPath(), $"vibe-attack-test-{Guid.NewGuid():N}.vocab");
        try
        {
            Assert.True(BpeVocabExporter.EnsureBpeVocab(bpeModel, tempVocab));
            var lines = File.ReadAllLines(tempVocab, Encoding.UTF8)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();

            Assert.True(lines.Count > 100, $"Expected >100 BPE vocab entries, got {lines.Count}");
            foreach (var line in lines)
            {
                var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                Assert.Equal(2, parts.Length);
                Assert.True(float.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out _),
                    $"Invalid score in bpe.vocab line: '{line}'");
            }

            output.WriteLine($"Exported {lines.Count} valid bpe.vocab entries from {bpeModel}");
        }
        finally
        {
            if (File.Exists(tempVocab))
            {
                File.Delete(tempVocab);
            }
        }
    }
}
