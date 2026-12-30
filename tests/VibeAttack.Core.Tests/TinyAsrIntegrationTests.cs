using System.Diagnostics;
using System.Text;
using VibeAttack.Core.Paths;
using VibeAttack.Core.Profiles;
using VibeAttack.Core.Speech;
using Xunit;
using Xunit.Abstractions;

namespace VibeAttack.Core.Tests;

public class TinyAsrIntegrationTests(ITestOutputHelper output)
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

    private static string? ResolveTestWav(string modelDir)
    {
        var candidates = new[]
        {
            Path.Combine(modelDir, "test_wavs", "0.wav"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "vibe-attack-models-cache",
                ModelManager.LegacySherpaModelName,
                "test_wavs",
                "0.wav")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static float[] ReadPcm16Wav(string wavPath, out int sampleRate)
    {
        using var fs = File.OpenRead(wavPath);
        using var br = new BinaryReader(fs);

        var riff = Encoding.ASCII.GetString(br.ReadBytes(4));
        Assert.Equal("RIFF", riff);
        br.ReadUInt32();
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
                br.ReadUInt32();
                br.ReadUInt16();
                bitsPerSample = br.ReadUInt16();
            }
            else if (chunkId == "data")
            {
                dataBytes = br.ReadBytes((int)chunkSize);
            }

            fs.Position = Math.Min(nextChunkPos, fs.Length);
        }

        Assert.Equal((ushort)1, audioFormat);
        Assert.Equal((ushort)16, bitsPerSample);
        Assert.True(channels >= 1);
        Assert.NotNull(dataBytes);

        var frameCount = dataBytes!.Length / (2 * channels);
        var samples = new float[frameCount];
        for (var i = 0; i < frameCount; i++)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++)
            {
                var s = BitConverter.ToInt16(dataBytes, (i * channels + c) * 2);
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
            {
                return trimmed[(wavName.Length + 1)..].Trim();
            }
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
        var hits = expWords.Count(w => actWords.Contains(w));
        return (double)hits / expWords.Length;
    }

    [Fact]
    public void TinyAsrSpeechEngine_TranscribesCachedTestWav_DefaultAndWithHd2Context()
    {
        var modelDir = ResolveTestModelDir();
        if (modelDir is null)
        {
            output.WriteLine("SKIPPED: No test model directory found. Set VIBE_ATTACK_TEST_MODEL_DIR to run TinyAsrIntegrationTests.");
            return;
        }

        var wavPath = ResolveTestWav(modelDir);
        if (wavPath is null)
        {
            output.WriteLine("SKIPPED: No test_wavs/0.wav found for TinyAsrIntegrationTests.");
            return;
        }

        var transPath = Path.Combine(Path.GetDirectoryName(wavPath)!, "trans.txt");
        var samples = ReadPcm16Wav(wavPath, out var sampleRate);
        Assert.Equal(16000, sampleRate);
        Assert.NotEmpty(samples);

        var expected = ReadExpectedTranscript(transPath, "0.wav") ?? string.Empty;
        output.WriteLine($"WAV 0.wav: {samples.Length} samples ({samples.Length / 16000.0:F2}s @ {sampleRate} Hz)");
        output.WriteLine($"Expected: \"{expected}\"");

        // 1. Default mode (no context biasing)
        using (var engine = new TinyAsrSpeechEngine())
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
            {
                Assert.True(overlap >= 0.60, $"Expected >= 60% word overlap. Expected='{expected}', Actual='{actual}'");
            }
        }

        // 2. With HD2 context biasing
        var repoRoot = ConfigAndProfileTests.FindRepoRoot();
        var hd2 = new ProfileStore(new PortablePaths(repoRoot)).Load("hd2");
        var hotwords = hd2.AllCommands().Select(c => c.Phrase).Distinct().ToList();

        using (var engine = new TinyAsrSpeechEngine())
        {
            var loadSw = Stopwatch.StartNew();
            engine.Load(modelDir, hotwords, ["calling", "requesting"]);
            loadSw.Stop();

            Assert.True(engine.IsHotwordsActive, "Expected TinyASR context biasing to activate.");

            var txSw = Stopwatch.StartNew();
            var actual = engine.TranscribeSamples(samples);
            txSw.Stop();

            var overlap = WordOverlap(expected, actual);
            output.WriteLine($"[HD2 Context ({hotwords.Count}), active={engine.IsHotwordsActive}] Load={loadSw.ElapsedMilliseconds}ms, Transcribe={txSw.ElapsedMilliseconds}ms, Overlap={overlap:P0}, Text=\"{actual}\"");

            Assert.False(string.IsNullOrWhiteSpace(actual));
            if (!string.IsNullOrEmpty(expected))
            {
                Assert.True(overlap >= 0.60, $"Expected >= 60% word overlap with context. Expected='{expected}', Actual='{actual}'");
            }
        }
    }

    [Theory]
    [InlineData(1.0f, "Normal")]
    [InlineData(0.08f, "Quiet0.08x")]
    public void TinyAsrSpeechEngine_LiveStreaming_CommitsFinalUtterance(float scale, string label)
    {
        var modelDir = ResolveTestModelDir();
        if (modelDir is null)
        {
            output.WriteLine("SKIPPED: No test model directory found.");
            return;
        }

        var wavPath = ResolveTestWav(modelDir);
        if (wavPath is null)
        {
            output.WriteLine("SKIPPED: No test_wavs/0.wav found.");
            return;
        }

        var samples = ReadPcm16Wav(wavPath, out var sampleRate);
        Assert.Equal(16000, sampleRate);
        if (MathF.Abs(scale - 1.0f) > 0.001f)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] *= scale;
            }
        }

        var transPath = Path.Combine(Path.GetDirectoryName(wavPath)!, "trans.txt");
        var expected = ReadExpectedTranscript(transPath, "0.wav") ?? string.Empty;

        var finals = new List<SpeechRecognitionEvent>();
        var finalSignal = new ManualResetEventSlim(false);

        using var engine = new TinyAsrSpeechEngine();
        engine.Load(modelDir, ["orbital napalm barrage", "machine gun", "resupply"], ["calling", "requesting"]);
        engine.Recognized += ev =>
        {
            if (ev.IsFinal)
            {
                lock (finals)
                {
                    finals.Add(ev);
                }

                finalSignal.Set();
            }
        };

        const int chunkSize = 1600; // 100ms
        for (var i = 0; i < samples.Length; i += chunkSize)
        {
            var len = Math.Min(chunkSize, samples.Length - i);
            var chunk = new float[len];
            Array.Copy(samples, i, chunk, 0, len);
            engine.FeedAudio(chunk);
        }

        var silence = new float[chunkSize];
        for (var k = 0; k < 40; k++) // 4.0s trailing silence so Silero VAD + EOU definitely commit
        {
            engine.FeedAudio(silence);
        }

        Assert.True(finalSignal.Wait(TimeSpan.FromSeconds(15)), $"[{label}] Timed out waiting for final TinyASR commit event.");
        Thread.Sleep(500);

        string combined;
        long lastLatency;
        lock (finals)
        {
            combined = string.Join(" ", finals.Select(f => f.Text)).Trim();
            lastLatency = finals[^1].LatencyMs;
        }

        var overlap = WordOverlap(expected, combined);
        output.WriteLine($"[{label}] Finals={finals.Count}, Latency={lastLatency}ms, Overlap={overlap:P0}, Text=\"{combined}\"");

        Assert.False(string.IsNullOrWhiteSpace(combined));
        if (!string.IsNullOrEmpty(expected))
        {
            Assert.True(overlap >= 0.60, $"[{label}] Expected >= 60% overlap. Expected='{expected}', Actual='{combined}'");
        }
    }
}
