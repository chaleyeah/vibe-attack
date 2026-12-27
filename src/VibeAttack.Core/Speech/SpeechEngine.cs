using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using SherpaOnnx;

namespace VibeAttack.Core.Speech;

public sealed record SpeechRecognitionEvent(string Text, bool IsFinal, long LatencyMs);

public interface ISpeechEngine : IDisposable
{
    bool IsLoaded { get; }

    bool IsHotwordsActive { get; }

    void Load(string modelDir, IReadOnlyList<string>? hotwordPhrases = null);

    void FeedAudio(float[] samples16k);

    void Reset();

    string TranscribeSamples(float[] samples16k);

    event Action<SpeechRecognitionEvent>? Recognized;
}

public sealed class SherpaSpeechEngine : ISpeechEngine
{
    private const int SampleRate = 16000;
    private const int MaxQueuedChunks = 128;

    private readonly ModelManager _modelManager = new();
    private readonly object _recognizerLock = new();
    private readonly ConcurrentQueue<float[]> _audioQueue = new();
    private readonly AutoResetEvent _wakeSignal = new(false);

    private OnlineRecognizer? _recognizer;
    private OnlineStream? _stream;
    private string? _tempHotwordsPath;
    private Thread? _workerThread;
    private volatile bool _stopWorker;
    private volatile bool _resetRequested;
    private volatile bool _isLoaded;
    private volatile bool _isHotwordsActive;
    private bool _disposed;

    public bool IsLoaded => _isLoaded;

    public bool IsHotwordsActive => _isHotwordsActive;

    public event Action<SpeechRecognitionEvent>? Recognized;

    public void Load(string modelDir, IReadOnlyList<string>? hotwordPhrases = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var files = _modelManager.ResolveModelFiles(modelDir)
            ?? throw new FileNotFoundException($"Required sherpa-onnx model files were not found in '{modelDir}'.");

        StopWorker();

        lock (_recognizerLock)
        {
            UnloadCore();

            var recognizer = CreateRecognizerWithFallback(files, hotwordPhrases, out var hotwordsTempPath, out var usedHotwords);
            _recognizer = recognizer;
            _stream = recognizer.CreateStream();
            _tempHotwordsPath = hotwordsTempPath;
            _isHotwordsActive = usedHotwords;
            WarmupStream(_recognizer, _stream);
            _isLoaded = true;
        }

        DrainAudioQueue();
        _stopWorker = false;
        _resetRequested = false;

        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "SherpaSpeechWorker"
        };
        _workerThread.Start();
    }

    public void FeedAudio(float[] samples16k)
    {
        if (!_isLoaded || _disposed || samples16k is null || samples16k.Length == 0)
        {
            return;
        }

        // Bounded drop-oldest queue keeps capture path non-blocking.
        while (_audioQueue.Count >= MaxQueuedChunks)
        {
            _audioQueue.TryDequeue(out _);
        }

        _audioQueue.Enqueue(samples16k);
        _wakeSignal.Set();
    }

    public void Reset()
    {
        if (!_isLoaded || _disposed)
        {
            return;
        }

        DrainAudioQueue();
        _resetRequested = true;
        _wakeSignal.Set();

        lock (_recognizerLock)
        {
            if (_recognizer is not null && _stream is not null)
            {
                _recognizer.Reset(_stream);
                WarmupStream(_recognizer, _stream);
            }
        }
    }

    public string TranscribeSamples(float[] samples16k)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (samples16k is null || samples16k.Length == 0)
        {
            return string.Empty;
        }

        lock (_recognizerLock)
        {
            if (_recognizer is null)
            {
                throw new InvalidOperationException("Speech engine is not loaded.");
            }

            using var stream = _recognizer.CreateStream();
            stream.AcceptWaveform(SampleRate, samples16k);

            // Append 0.5s of trailing silence so streaming Zipformer flushes its final frames.
            var tailSilence = new float[SampleRate / 2];
            stream.AcceptWaveform(SampleRate, tailSilence);
            stream.InputFinished();

            while (_recognizer.IsReady(stream))
            {
                _recognizer.Decode(stream);
            }

            return _recognizer.GetResult(stream).Text.Trim();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopWorker();

        lock (_recognizerLock)
        {
            UnloadCore();
        }

        _wakeSignal.Dispose();
    }

    private void WorkerLoop()
    {
        var gate = new SpeechActivityGate();
        var tailFlushSilence = new float[9600]; // 0.6s @ 16 kHz
        string lastPartial = string.Empty;
        Stopwatch? utteranceWatch = null;
        Stopwatch? lastChangeWatch = null;

        while (!_stopWorker)
        {
            _wakeSignal.WaitOne(50);

            if (_stopWorker)
            {
                break;
            }

            if (_resetRequested)
            {
                _resetRequested = false;
                gate.Reset();
                lastPartial = string.Empty;
                utteranceWatch = null;
                lastChangeWatch = null;
            }

            while (!_stopWorker && _audioQueue.TryDequeue(out var chunk))
            {
                var toFeed = gate.Process(chunk, out var closedByHangover);
                if (toFeed.Count == 0 && !closedByHangover)
                {
                    continue;
                }

                SpeechRecognitionEvent? emitEvent = null;

                lock (_recognizerLock)
                {
                    if (_recognizer is null || _stream is null)
                    {
                        break;
                    }

                    foreach (var buffer in toFeed)
                    {
                        _stream.AcceptWaveform(SampleRate, buffer);
                    }

                    while (_recognizer.IsReady(_stream))
                    {
                        _recognizer.Decode(_stream);
                    }

                    var result = _recognizer.GetResult(_stream);
                    var text = result.Text.Trim();
                    var isEndpoint = _recognizer.IsEndpoint(_stream);

                    if (!string.IsNullOrEmpty(text) && utteranceWatch is null)
                    {
                        utteranceWatch = Stopwatch.StartNew();
                    }

                    if (isEndpoint)
                    {
                        if (!string.IsNullOrEmpty(text))
                        {
                            var latency = lastChangeWatch?.ElapsedMilliseconds ?? utteranceWatch?.ElapsedMilliseconds ?? 0;
                            emitEvent = new SpeechRecognitionEvent(text, IsFinal: true, LatencyMs: latency);
                        }

                        _recognizer.Reset(_stream);
                        WarmupStream(_recognizer, _stream);
                        gate.NotifyEndpoint();
                        lastPartial = string.Empty;
                        utteranceWatch = null;
                        lastChangeWatch = null;
                    }
                    else if (closedByHangover)
                    {
                        if (!string.IsNullOrEmpty(text))
                        {
                            _stream.AcceptWaveform(SampleRate, tailFlushSilence);
                            while (_recognizer.IsReady(_stream))
                            {
                                _recognizer.Decode(_stream);
                            }

                            var flushed = _recognizer.GetResult(_stream).Text.Trim();
                            if (!string.IsNullOrEmpty(flushed))
                            {
                                var latency = lastChangeWatch?.ElapsedMilliseconds ?? utteranceWatch?.ElapsedMilliseconds ?? 0;
                                emitEvent = new SpeechRecognitionEvent(flushed, IsFinal: true, LatencyMs: latency);
                            }
                        }

                        _recognizer.Reset(_stream);
                        WarmupStream(_recognizer, _stream);
                        lastPartial = string.Empty;
                        utteranceWatch = null;
                        lastChangeWatch = null;
                    }
                    else if (!string.IsNullOrEmpty(text) && !string.Equals(text, lastPartial, StringComparison.Ordinal))
                    {
                        lastPartial = text;
                        lastChangeWatch = Stopwatch.StartNew();
                        var latency = utteranceWatch?.ElapsedMilliseconds ?? 0;
                        emitEvent = new SpeechRecognitionEvent(text, IsFinal: false, LatencyMs: latency);
                    }
                }

                if (emitEvent is not null)
                {
                    try
                    {
                        Recognized?.Invoke(emitEvent);
                    }
                    catch
                    {
                        // Do not allow subscriber exceptions to terminate the ASR worker thread.
                    }
                }
            }
        }
    }

    private void StopWorker()
    {
        _stopWorker = true;
        _wakeSignal.Set();

        var worker = _workerThread;
        _workerThread = null;
        if (worker is not null && worker.IsAlive && worker != Thread.CurrentThread)
        {
            worker.Join(TimeSpan.FromSeconds(3));
        }
    }

    private void UnloadCore()
    {
        _isLoaded = false;
        _isHotwordsActive = false;

        if (_stream is not null)
        {
            _stream.Dispose();
            _stream = null;
        }

        if (_recognizer is not null)
        {
            _recognizer.Dispose();
            _recognizer = null;
        }

        if (!string.IsNullOrEmpty(_tempHotwordsPath) && File.Exists(_tempHotwordsPath))
        {
            try
            {
                File.Delete(_tempHotwordsPath);
            }
            catch
            {
                // Best-effort cleanup of temp hotwords file.
            }
        }

        _tempHotwordsPath = null;
    }

    private void DrainAudioQueue()
    {
        while (_audioQueue.TryDequeue(out _))
        {
        }
    }

    private static void WarmupStream(OnlineRecognizer recognizer, OnlineStream stream)
    {
        // Feed 0.25s of silence to warm the encoder's left-context cache before the first word.
        var silence = new float[4000];
        stream.AcceptWaveform(SampleRate, silence);
        while (recognizer.IsReady(stream))
        {
            recognizer.Decode(stream);
        }
    }

    private static OnlineRecognizer CreateRecognizerWithFallback(
        ModelFiles files,
        IReadOnlyList<string>? hotwordPhrases,
        out string? tempHotwordsPath,
        out bool usedHotwords)
    {
        tempHotwordsPath = null;
        usedHotwords = false;
        var numThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

        var cleanedHotwords = hotwordPhrases?
            .Select(p => p?.Trim().ToUpperInvariant() ?? string.Empty)
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // sherpa-onnx hotwords with BPE require a text `bpe.vocab` file (token + score per line),
        // NOT binary SentencePiece `bpe.model`; passing `bpe.model` causes a native process abort.
        var modelDir = Path.GetDirectoryName(files.TokensPath);
        var bpeVocabPath = string.IsNullOrEmpty(modelDir)
            ? null
            : Path.Combine(modelDir, "bpe.vocab");

        if (cleanedHotwords is { Count: > 0 } && !string.IsNullOrEmpty(bpeVocabPath))
        {
            BpeVocabExporter.EnsureBpeVocab(files.BpeModelPath, bpeVocabPath);
        }

        if (cleanedHotwords is { Count: > 0 } && IsValidBpeVocabFile(bpeVocabPath))
        {
            string? hotwordsFile = null;
            try
            {
                hotwordsFile = Path.Combine(Path.GetTempPath(), $"vibe-attack-hotwords-{Guid.NewGuid():N}.txt");
                File.WriteAllLines(hotwordsFile, cleanedHotwords, new UTF8Encoding(false));

                var beamConfig = BuildBaseConfig(files, numThreads);
                beamConfig.DecodingMethod = "modified_beam_search";
                beamConfig.MaxActivePaths = 4;
                beamConfig.HotwordsFile = hotwordsFile;
                beamConfig.HotwordsScore = 2.0f;
                beamConfig.ModelConfig.ModelingUnit = "bpe";
                beamConfig.ModelConfig.BpeVocab = bpeVocabPath!;

                var beamRecognizer = new OnlineRecognizer(beamConfig);
                using (var probe = beamRecognizer.CreateStream())
                {
                    if (probe.Handle == IntPtr.Zero)
                    {
                        beamRecognizer.Dispose();
                        throw new InvalidOperationException("Hotword recognizer failed to create a valid stream.");
                    }
                }

                tempHotwordsPath = hotwordsFile;
                usedHotwords = true;
                return beamRecognizer;
            }
            catch
            {
                if (!string.IsNullOrEmpty(hotwordsFile) && File.Exists(hotwordsFile))
                {
                    try
                    {
                        File.Delete(hotwordsFile);
                    }
                    catch
                    {
                        // Ignore temp file cleanup error.
                    }
                }
            }
        }

        var greedyConfig = BuildBaseConfig(files, numThreads);
        greedyConfig.DecodingMethod = "greedy_search";
        return new OnlineRecognizer(greedyConfig);
    }

    private static bool IsValidBpeVocabFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            foreach (var rawLine in File.ReadLines(path, Encoding.UTF8))
            {
                var line = rawLine.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 2 && float.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out _);
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static OnlineRecognizerConfig BuildBaseConfig(ModelFiles files, int numThreads)
    {
        return new OnlineRecognizerConfig
        {
            FeatConfig = new FeatureConfig
            {
                SampleRate = SampleRate,
                FeatureDim = 80
            },
            ModelConfig = new OnlineModelConfig
            {
                Transducer = new OnlineTransducerModelConfig
                {
                    Encoder = files.EncoderPath,
                    Decoder = files.DecoderPath,
                    Joiner = files.JoinerPath
                },
                Tokens = files.TokensPath,
                NumThreads = numThreads,
                Provider = "cpu",
                Debug = 0
            },
            EnableEndpoint = 1,
            Rule1MinTrailingSilence = 2.0f,
            Rule2MinTrailingSilence = 0.55f,
            Rule3MinUtteranceLength = 10.0f
        };
    }
}
