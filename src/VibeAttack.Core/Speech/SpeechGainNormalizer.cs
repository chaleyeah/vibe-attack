namespace VibeAttack.Core.Speech;

/// <summary>
/// Speech-only adaptive gain normalizer with smooth soft limiting.
/// Only runs on chunks emitted after <see cref="SpeechActivityGate"/> opens so idle room noise
/// is never boosted, while quiet headset microphones are lifted into Zipformer's ideal RMS range.
/// </summary>
public sealed class SpeechGainNormalizer
{
    public const float DefaultTargetRms = 0.08f;
    public const float DefaultMaxGain = 10.0f;
    public const float DefaultInitialSpeechRms = 0.02f;
    public const float SoftLimitThreshold = 0.75f;
    public const float MaxOutputAmplitude = 0.95f;

    private const float MinSpeechRms = 0.002f;
    private const float MaxSpeechRms = 0.5f;
    private const float AttackAlpha = 0.30f;
    private const float DecayAlpha = 0.04f;
    private const float GainSmoothAlpha = 0.35f;
    private const float SoftLimitHeadroom = MaxOutputAmplitude - SoftLimitThreshold; // 0.20f

    private readonly float _targetRms;
    private readonly float _maxGain;
    private readonly float _initialSpeechRms;
    private float _appliedGain;

    public SpeechGainNormalizer(
        float targetRms = DefaultTargetRms,
        float maxGain = DefaultMaxGain,
        float initialSpeechRms = DefaultInitialSpeechRms)
    {
        if (targetRms <= 0f) throw new ArgumentOutOfRangeException(nameof(targetRms));
        if (maxGain < 1.0f) throw new ArgumentOutOfRangeException(nameof(maxGain));

        _targetRms = targetRms;
        _maxGain = maxGain;
        _initialSpeechRms = Math.Clamp(initialSpeechRms, MinSpeechRms, MaxSpeechRms);
        CurrentSpeechRms = _initialSpeechRms;
        _appliedGain = CurrentGain;
    }

    public float CurrentSpeechRms { get; private set; }

    public float CurrentGain => Math.Clamp(_targetRms / CurrentSpeechRms, 1.0f, _maxGain);

    public float[] Process(float[] samples, float minSpeechRms)
    {
        if (samples is null || samples.Length == 0)
        {
            return Array.Empty<float>();
        }

        var rms = ComputeRms(samples);
        if (rms >= minSpeechRms)
        {
            // Fast attack on louder speech drops gain immediately; slow decay keeps soft trailing syllables lifted.
            var alpha = rms > CurrentSpeechRms ? AttackAlpha : DecayAlpha;
            CurrentSpeechRms = Math.Clamp(
                CurrentSpeechRms + alpha * (rms - CurrentSpeechRms),
                MinSpeechRms,
                MaxSpeechRms);
        }

        var targetGain = CurrentGain;
        _appliedGain += GainSmoothAlpha * (targetGain - _appliedGain);

        var gain = _appliedGain;
        var output = new float[samples.Length];

        if (gain <= 1.01f)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                output[i] = SoftLimit(samples[i]);
            }

            return output;
        }

        for (var i = 0; i < samples.Length; i++)
        {
            output[i] = SoftLimit(samples[i] * gain);
        }

        return output;
    }

    public void Reset()
    {
        CurrentSpeechRms = _initialSpeechRms;
        _appliedGain = CurrentGain;
    }

    private static float SoftLimit(float sample)
    {
        var abs = MathF.Abs(sample);
        if (abs <= SoftLimitThreshold)
        {
            return sample;
        }

        var excess = abs - SoftLimitThreshold;
        var limited = SoftLimitThreshold + (SoftLimitHeadroom * MathF.Tanh(excess / SoftLimitHeadroom));
        return MathF.CopySign(limited, sample);
    }

    private static float ComputeRms(float[] samples)
    {
        double sumSq = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            sumSq += s * s;
        }

        return MathF.Sqrt((float)(sumSq / samples.Length));
    }
}
