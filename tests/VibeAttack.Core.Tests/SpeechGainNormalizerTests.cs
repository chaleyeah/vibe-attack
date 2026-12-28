using VibeAttack.Core.Speech;
using Xunit;

namespace VibeAttack.Core.Tests;

public class SpeechGainNormalizerTests
{
    private static float[] SineWave(int samples, float amplitude, float freqHz = 440f, int sampleRate = 16000)
    {
        var data = new float[samples];
        for (var i = 0; i < samples; i++)
        {
            data[i] = amplitude * MathF.Sin(2f * MathF.PI * freqHz * i / sampleRate);
        }

        return data;
    }

    private static float Rms(float[] samples)
    {
        double sumSq = 0.0;
        foreach (var s in samples)
        {
            sumSq += s * s;
        }

        return MathF.Sqrt((float)(sumSq / samples.Length));
    }

    [Fact]
    public void QuietSpeech_BoostedTowardTargetRms_WithinSafePeak()
    {
        var normalizer = new SpeechGainNormalizer();
        // Sine amplitude 0.00707 -> RMS ~0.005
        var chunk = SineWave(1600, 0.005f * MathF.Sqrt(2f));

        float[] last = [];
        for (var i = 0; i < 60; i++)
        {
            last = normalizer.Process(chunk, minSpeechRms: 0.0016f);
        }

        var outRms = Rms(last);
        Assert.True(outRms > 0.03f, $"Expected boosted RMS > 0.03, got {outRms}");
        Assert.True(outRms <= 0.10f, $"Expected boosted RMS <= 0.10, got {outRms}");
        Assert.All(last, s => Assert.InRange(s, -SpeechGainNormalizer.MaxOutputAmplitude, SpeechGainNormalizer.MaxOutputAmplitude));
    }

    [Fact]
    public void LoudSpeech_StaysAtUnityGain()
    {
        var normalizer = new SpeechGainNormalizer();
        // Sine amplitude 0.212 -> RMS ~0.15 (> target 0.08)
        var chunk = SineWave(1600, 0.15f * MathF.Sqrt(2f));

        float[] last = [];
        for (var i = 0; i < 30; i++)
        {
            last = normalizer.Process(chunk, minSpeechRms: 0.0016f);
        }

        Assert.InRange(normalizer.CurrentGain, 0.99f, 1.01f);
        var inRms = Rms(chunk);
        var outRms = Rms(last);
        Assert.InRange(outRms, inRms * 0.98f, inRms * 1.02f);
    }

    [Fact]
    public void SilenceBelowThreshold_DoesNotInflateGain()
    {
        var normalizer = new SpeechGainNormalizer();
        var initialGain = normalizer.CurrentGain;
        var initialRms = normalizer.CurrentSpeechRms;

        var silence = SineWave(1600, 0.0005f);
        for (var i = 0; i < 50; i++)
        {
            normalizer.Process(silence, minSpeechRms: 0.0016f);
        }

        Assert.Equal(initialRms, normalizer.CurrentSpeechRms);
        Assert.Equal(initialGain, normalizer.CurrentGain);
    }

    [Fact]
    public void HotPlosive_SoftLimitedBelowMaxAmplitude()
    {
        var normalizer = new SpeechGainNormalizer(targetRms: 0.08f, maxGain: 10.0f, initialSpeechRms: 0.008f);
        var spike = new float[1600];
        Array.Fill(spike, 0.005f);
        spike[100] = 0.90f;
        spike[200] = -0.95f;

        var output = normalizer.Process(spike, minSpeechRms: 0.0016f);

        Assert.All(output, s => Assert.InRange(s, -SpeechGainNormalizer.MaxOutputAmplitude, SpeechGainNormalizer.MaxOutputAmplitude));
        Assert.True(output[100] > SpeechGainNormalizer.SoftLimitThreshold);
        Assert.True(output[200] < -SpeechGainNormalizer.SoftLimitThreshold);
    }
}
