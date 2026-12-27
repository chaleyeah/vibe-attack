using VibeAttack.Core.Speech;
using Xunit;

namespace VibeAttack.Core.Tests;

public class SpeechActivityGateTests
{
    private static float[] ConstantChunk(int samples, float amplitude)
    {
        var data = new float[samples];
        Array.Fill(data, amplitude);
        return data;
    }

    [Fact]
    public void QuietRoomNoise_NeverOpensGate()
    {
        var gate = new SpeechActivityGate();

        // Low room hiss (rms = 0.0005)
        for (var i = 0; i < 40; i++)
        {
            var output = gate.Process(ConstantChunk(1600, 0.0005f), out var closed);
            Assert.Empty(output);
            Assert.False(closed);
            Assert.False(gate.IsOpen);
        }

        // Adapt noise floor upward with steady low hum (0.002f < initial OpenThreshold ~0.00256f)
        for (var i = 0; i < 200; i++)
        {
            gate.Process(ConstantChunk(1600, 0.002f), out _);
        }

        Assert.True(gate.OpenThreshold > 0.004f, $"Expected adapted OpenThreshold > 0.004, got {gate.OpenThreshold}");

        // Steady 0.004f stays below adapted threshold and never opens the gate.
        for (var i = 0; i < 20; i++)
        {
            var output = gate.Process(ConstantChunk(1600, 0.004f), out var closed);
            Assert.Empty(output);
            Assert.False(closed);
            Assert.False(gate.IsOpen);
        }
    }

    [Fact]
    public void SpeechBurst_OpensGateWithPreRollPrepended()
    {
        var gate = new SpeechActivityGate(preRollSamples: 4000, hangoverSamples: 19200);

        // Feed 3 quiet chunks (4800 samples > 4000 pre-roll capacity).
        gate.Process(ConstantChunk(1600, 0.0001f), out _);
        gate.Process(ConstantChunk(1600, 0.0002f), out _);
        gate.Process(ConstantChunk(1600, 0.0003f), out _);

        var speechChunk = ConstantChunk(1600, 0.05f);
        var output = gate.Process(speechChunk, out var closed);

        Assert.True(gate.IsOpen);
        Assert.False(closed);
        Assert.Equal(2, output.Count);
        Assert.Equal(4000, output[0].Length);
        // Oldest sample kept should be from the 0.0001f chunk tail (last 800 of 1600).
        Assert.Equal(0.0001f, output[0][0]);
        // Newest sample in pre-roll should be from the 0.0003f chunk.
        Assert.Equal(0.0003f, output[0][^1]);
        Assert.Same(speechChunk, output[1]);
    }

    [Fact]
    public void Hangover_StaysOpenForBriefPauseAndClosesAfterProlongedSilence()
    {
        var gate = new SpeechActivityGate(preRollSamples: 1600, hangoverSamples: 19200);

        gate.Process(ConstantChunk(1600, 0.05f), out _);
        Assert.True(gate.IsOpen);

        // Brief pause: 0.8s (12800 samples < 19200 hangover) -> stays open.
        for (var i = 0; i < 8; i++)
        {
            var output = gate.Process(ConstantChunk(1600, 0.0001f), out var closed);
            Assert.Single(output);
            Assert.False(closed);
            Assert.True(gate.IsOpen);
        }

        // Another 0.4s (6400 samples) reaches 19200 -> closes on the 4th chunk.
        bool closedAtEnd = false;
        for (var i = 0; i < 4; i++)
        {
            gate.Process(ConstantChunk(1600, 0.0001f), out closedAtEnd);
        }

        Assert.True(closedAtEnd);
        Assert.False(gate.IsOpen);
    }

    [Fact]
    public void NotifyEndpoint_ImmediatelyClosesGate()
    {
        var gate = new SpeechActivityGate();
        gate.Process(ConstantChunk(1600, 0.05f), out _);
        Assert.True(gate.IsOpen);

        gate.NotifyEndpoint();
        Assert.False(gate.IsOpen);

        var nextQuiet = gate.Process(ConstantChunk(1600, 0.0001f), out var closed);
        Assert.Empty(nextQuiet);
        Assert.False(closed);
    }
}
