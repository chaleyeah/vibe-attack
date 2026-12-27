using System.Threading.Channels;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Enums;
using SoundFlow.Structs;

namespace VibeAttack.Core.Audio;

public sealed record AudioDeviceInfo(string Name, bool IsDefault);

public interface IAudioCapture : IDisposable
{
    IReadOnlyList<AudioDeviceInfo> ListInputDevices();

    string? ActiveDeviceName { get; }

    float CurrentLevel { get; }

    bool IsCapturing { get; }

    void Start(string? deviceName);

    void Stop();

    event Action<float[]>? AudioChunkReceived;
}

public sealed class SoundFlowAudioCapture : IAudioCapture
{
    public const int TargetSampleRate = 16000;
    public const int TargetChannels = 1;
    private const int ChannelCapacity = 64;

    private readonly object _gate = new();
    private readonly MiniAudioEngine _engine;
    private readonly Channel<float[]> _chunks;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Task _dispatchTask;

    private AudioCaptureDevice? _captureDevice;
    private float _currentLevel;
    private volatile bool _isCapturing;
    private string? _activeDeviceName;
    private bool _disposed;

    public SoundFlowAudioCapture()
    {
        _engine = new MiniAudioEngine();
        _chunks = Channel.CreateBounded<float[]>(new BoundedChannelOptions(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        _dispatchTask = Task.Run(DispatchLoopAsync);
    }

    public string? ActiveDeviceName
    {
        get
        {
            lock (_gate)
            {
                return _activeDeviceName;
            }
        }
    }

    public float CurrentLevel => Volatile.Read(ref _currentLevel);

    public bool IsCapturing => _isCapturing;

    public event Action<float[]>? AudioChunkReceived;

    public IReadOnlyList<AudioDeviceInfo> ListInputDevices()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _engine.UpdateAudioDevicesInfo();
            return _engine.CaptureDevices
                .Select(d => new AudioDeviceInfo(d.Name, d.IsDefault))
                .ToList();
        }
    }

    public void Start(string? deviceName)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopCore();

            _engine.UpdateAudioDevicesInfo();
            var devices = _engine.CaptureDevices;
            if (devices is null || devices.Length == 0)
            {
                throw new InvalidOperationException("No audio input devices were detected.");
            }

            DeviceInfo selected;
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                var requested = deviceName.Trim();
                DeviceInfo? match = null;
                foreach (var device in devices)
                {
                    if (string.Equals(device.Name, requested, StringComparison.OrdinalIgnoreCase))
                    {
                        match = device;
                        break;
                    }
                }

                if (match is null)
                {
                    var available = string.Join(", ", devices.Select(d => $"'{d.Name}'"));
                    throw new InvalidOperationException(
                        $"Selected microphone '{requested}' was not found. Available devices: {available}.");
                }

                selected = match.Value;
            }
            else
            {
                var defaultDevice = devices.FirstOrDefault(d => d.IsDefault);
                selected = string.IsNullOrEmpty(defaultDevice.Name) ? devices[0] : defaultDevice;
            }

            var format = new AudioFormat
            {
                Format = SampleFormat.F32,
                Channels = TargetChannels,
                Layout = ChannelLayout.Mono,
                SampleRate = TargetSampleRate
            };

            var capture = _engine.InitializeCaptureDevice(selected, format);
            capture.OnAudioProcessed += OnAudioProcessed;
            try
            {
                capture.Start();
            }
            catch
            {
                capture.OnAudioProcessed -= OnAudioProcessed;
                capture.Dispose();
                throw;
            }

            _captureDevice = capture;
            _activeDeviceName = selected.Name;
            _isCapturing = true;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            StopCore();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopCore();
        }

        _chunks.Writer.TryComplete();
        _disposeCts.Cancel();

        try
        {
            _dispatchTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // Best-effort shutdown.
        }

        _engine.Dispose();
        _disposeCts.Dispose();
    }

    private void StopCore()
    {
        var device = _captureDevice;
        _captureDevice = null;
        _isCapturing = false;
        _activeDeviceName = null;
        Volatile.Write(ref _currentLevel, 0f);

        if (device is not null)
        {
            device.OnAudioProcessed -= OnAudioProcessed;
            try
            {
                device.Stop();
            }
            catch
            {
                // Ignore stop errors on disconnected devices.
            }

            try
            {
                device.Dispose();
            }
            catch
            {
                // Ignore dispose errors on disconnected devices.
            }
        }

        // Drain any stale chunks queued prior to stop.
        while (_chunks.Reader.TryRead(out _))
        {
        }
    }

    // Real-time audio callback: no locks, no logging, no blocking.
    private void OnAudioProcessed(Span<float> samples, Capability capability)
    {
        if (samples.IsEmpty || !_isCapturing)
        {
            return;
        }

        double sumSq = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            sumSq += s * s;
        }

        var rms = MathF.Sqrt((float)(sumSq / samples.Length));
        var prev = Volatile.Read(ref _currentLevel);
        var smoothed = rms >= prev ? rms : prev * 0.85f;
        if (smoothed < 0.0001f) smoothed = 0f;
        Volatile.Write(ref _currentLevel, Math.Clamp(smoothed, 0f, 1f));

        var copy = samples.ToArray();
        _chunks.Writer.TryWrite(copy);
    }

    private async Task DispatchLoopAsync()
    {
        var reader = _chunks.Reader;
        try
        {
            while (await reader.WaitToReadAsync(_disposeCts.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var chunk))
                {
                    if (!_isCapturing)
                    {
                        continue;
                    }

                    try
                    {
                        AudioChunkReceived?.Invoke(chunk);
                    }
                    catch
                    {
                        // Do not allow subscriber exceptions to kill the capture dispatcher.
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
