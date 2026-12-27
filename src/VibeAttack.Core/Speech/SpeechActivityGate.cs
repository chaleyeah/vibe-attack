namespace VibeAttack.Core.Speech;

/// <summary>
/// Adaptive RMS noise-floor gate with circular pre-roll and hangover.
/// Keeps idle room noise / fan hiss out of the streaming ASR recognizer while preserving
/// soft speech onsets (like leading /k/ in "Calling") and brief mid-phrase pauses.
/// </summary>
public sealed class SpeechActivityGate
{
    public const int DefaultPreRollSamples = 4000;   // 250 ms @ 16 kHz
    public const int DefaultHangoverSamples = 19200; // 1.2 s @ 16 kHz
    public const float DefaultMinOpenRms = 0.0025f;
    public const float DefaultFloorMultiplier = 3.2f;
    public const float DefaultCloseRatio = 0.55f;
    public const float InitialNoiseFloorRms = 0.0008f;
    private const float MinNoiseFloorRms = 0.0002f;
    private const float MaxNoiseFloorRms = 0.02f;

    private readonly float[] _preRoll;
    private readonly int _hangoverSamples;
    private readonly float _minOpenRms;
    private readonly float _floorMultiplier;
    private readonly float _closeRatio;

    private int _preRollWritePos;
    private int _preRollCount;
    private int _remainingHangover;

    public SpeechActivityGate(
        int preRollSamples = DefaultPreRollSamples,
        int hangoverSamples = DefaultHangoverSamples,
        float minOpenRms = DefaultMinOpenRms,
        float floorMultiplier = DefaultFloorMultiplier,
        float closeRatio = DefaultCloseRatio,
        float initialNoiseFloorRms = InitialNoiseFloorRms)
    {
        if (preRollSamples < 0) throw new ArgumentOutOfRangeException(nameof(preRollSamples));
        if (hangoverSamples < 0) throw new ArgumentOutOfRangeException(nameof(hangoverSamples));

        _preRoll = new float[preRollSamples];
        _hangoverSamples = hangoverSamples;
        _minOpenRms = minOpenRms;
        _floorMultiplier = floorMultiplier;
        _closeRatio = closeRatio;
        NoiseFloorRms = Math.Clamp(initialNoiseFloorRms, MinNoiseFloorRms, MaxNoiseFloorRms);
    }

    public bool IsOpen { get; private set; }

    public float NoiseFloorRms { get; private set; }

    public float OpenThreshold => Math.Max(_minOpenRms, NoiseFloorRms * _floorMultiplier);

    public float CloseThreshold => OpenThreshold * _closeRatio;

    public IReadOnlyList<float[]> Process(float[] chunk, out bool closedByHangover)
    {
        closedByHangover = false;
        if (chunk is null || chunk.Length == 0)
        {
            return Array.Empty<float[]>();
        }

        var rms = ComputeRms(chunk);

        if (!IsOpen)
        {
            if (rms >= OpenThreshold)
            {
                IsOpen = true;
                _remainingHangover = _hangoverSamples;

                var preRoll = DrainPreRoll();
                if (preRoll.Length > 0)
                {
                    return [preRoll, chunk];
                }

                return [chunk];
            }

            // Asymmetric EMA: track drops quickly, creep up slowly on gentle room noise.
            var alpha = rms < NoiseFloorRms ? 0.05f : 0.01f;
            NoiseFloorRms = Math.Clamp(
                NoiseFloorRms + alpha * (rms - NoiseFloorRms),
                MinNoiseFloorRms,
                MaxNoiseFloorRms);

            AppendPreRoll(chunk);
            return Array.Empty<float[]>();
        }

        if (rms >= CloseThreshold)
        {
            _remainingHangover = _hangoverSamples;
        }
        else
        {
            _remainingHangover -= chunk.Length;
        }

        if (_remainingHangover <= 0)
        {
            IsOpen = false;
            _remainingHangover = 0;
            ClearPreRoll();
            closedByHangover = true;
        }

        return [chunk];
    }

    public void NotifyEndpoint()
    {
        IsOpen = false;
        _remainingHangover = 0;
        ClearPreRoll();
    }

    public void Reset()
    {
        IsOpen = false;
        _remainingHangover = 0;
        ClearPreRoll();
    }

    private void AppendPreRoll(float[] chunk)
    {
        if (_preRoll.Length == 0)
        {
            return;
        }

        var offset = 0;
        var length = chunk.Length;
        if (length >= _preRoll.Length)
        {
            offset = length - _preRoll.Length;
            length = _preRoll.Length;
            Array.Copy(chunk, offset, _preRoll, 0, length);
            _preRollWritePos = 0;
            _preRollCount = _preRoll.Length;
            return;
        }

        var firstPart = Math.Min(length, _preRoll.Length - _preRollWritePos);
        Array.Copy(chunk, offset, _preRoll, _preRollWritePos, firstPart);
        var remaining = length - firstPart;
        if (remaining > 0)
        {
            Array.Copy(chunk, offset + firstPart, _preRoll, 0, remaining);
        }

        _preRollWritePos = (_preRollWritePos + length) % _preRoll.Length;
        _preRollCount = Math.Min(_preRollCount + length, _preRoll.Length);
    }

    private float[] DrainPreRoll()
    {
        if (_preRollCount == 0)
        {
            return Array.Empty<float>();
        }

        var result = new float[_preRollCount];
        var start = (_preRollWritePos - _preRollCount + _preRoll.Length) % _preRoll.Length;
        var firstPart = Math.Min(_preRollCount, _preRoll.Length - start);
        Array.Copy(_preRoll, start, result, 0, firstPart);
        var remaining = _preRollCount - firstPart;
        if (remaining > 0)
        {
            Array.Copy(_preRoll, 0, result, firstPart, remaining);
        }

        ClearPreRoll();
        return result;
    }

    private void ClearPreRoll()
    {
        _preRollWritePos = 0;
        _preRollCount = 0;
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
