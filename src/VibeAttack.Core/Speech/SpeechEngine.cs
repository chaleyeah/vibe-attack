using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace VibeAttack.Core.Speech;

public sealed record SpeechRecognitionEvent(string Text, bool IsFinal, long LatencyMs);

public interface ISpeechEngine : IDisposable
{
    bool IsLoaded { get; }

    bool IsHotwordsActive { get; }

    void Load(string modelDir, IReadOnlyList<string>? hotwordPhrases = null, IReadOnlyList<string>? wakePhrases = null);

    void FeedAudio(float[] samples16k);

    void Reset();

    string TranscribeSamples(float[] samples16k);

    event Action<SpeechRecognitionEvent>? Recognized;
}

public sealed class TinyAsrSpeechEngine : ISpeechEngine
{
    private const string DefaultLanguage = "en";
    private const uint DefaultBeam = 4;
    private const float DefaultContextScore = 1.3f;
    private const int MaxQueuedChunks = 128;

    private readonly ModelManager _modelManager = new();
    private readonly object _engineLock = new();
    private readonly ConcurrentQueue<float[]> _audioQueue = new();
    private readonly AutoResetEvent _wakeSignal = new(false);

    private IntPtr _models;
    private IntPtr _session;
    private string? _contextTitle;
    private string? _contextDescription;
    private Thread? _workerThread;
    private volatile bool _stopWorker;
    private volatile bool _resetRequested;
    private volatile bool _isLoaded;
    private volatile bool _isHotwordsActive;
    private bool _disposed;

    public bool IsLoaded => _isLoaded;

    public bool IsHotwordsActive => _isHotwordsActive;

    public event Action<SpeechRecognitionEvent>? Recognized;

    public void Load(string modelDir, IReadOnlyList<string>? hotwordPhrases = null, IReadOnlyList<string>? wakePhrases = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var files = _modelManager.ResolveModelFiles(modelDir)
            ?? throw new FileNotFoundException($"Required TinyASR model files were not found in '{modelDir}'.");

        StopWorker();

        lock (_engineLock)
        {
            UnloadCore();

            var err = new byte[512];
            var models = TinyAsrNative.tinyasr_load_file(files.AsrModelPath, files.VadModelPath, err, (nuint)err.Length);
            if (models == IntPtr.Zero)
            {
                throw new InvalidOperationException($"Failed to load TinyASR model: {TinyAsrNative.ReadErr(err)}");
            }

            var threads = (uint)Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
            TinyAsrNative.tinyasr_set_threads(models, threads);

            BuildContextStrings(hotwordPhrases, wakePhrases, out _contextTitle, out _contextDescription);
            var session = CreateSessionLocked(models, _contextTitle, _contextDescription, out var contextActive);
            if (session == IntPtr.Zero)
            {
                TinyAsrNative.tinyasr_free(models);
                throw new InvalidOperationException("Failed to create TinyASR live session.");
            }

            _models = models;
            _session = session;
            _isHotwordsActive = contextActive;
            _isLoaded = true;
        }

        DrainAudioQueue();
        _stopWorker = false;
        _resetRequested = false;

        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "TinyAsrSpeechWorker"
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

        lock (_engineLock)
        {
            RecreateSessionLocked();
        }
    }

    public string TranscribeSamples(float[] samples16k)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (samples16k is null || samples16k.Length == 0)
        {
            return string.Empty;
        }

        lock (_engineLock)
        {
            if (_models == IntPtr.Zero)
            {
                throw new InvalidOperationException("Speech engine is not loaded.");
            }

            var err = new byte[512];
            var file = TinyAsrNative.tinyasr_file_new(_models, DefaultLanguage, DefaultBeam, err, (nuint)err.Length);
            if (file == IntPtr.Zero)
            {
                throw new InvalidOperationException($"Failed to create TinyASR file recognizer: {TinyAsrNative.ReadErr(err)}");
            }

            try
            {
                if (!string.IsNullOrEmpty(_contextTitle) || !string.IsNullOrEmpty(_contextDescription))
                {
                    TinyAsrNative.tinyasr_file_set_context(file, _contextTitle, _contextDescription, null, DefaultContextScore);
                }

                TinyAsrNative.tinyasr_file_push(file, samples16k, (nuint)samples16k.Length);
                TinyAsrNative.tinyasr_file_finish(file);

                var sb = new StringBuilder();
                while (true)
                {
                    var ptr = TinyAsrNative.tinyasr_file_next(file);
                    if (ptr == IntPtr.Zero)
                    {
                        break;
                    }

                    var json = Marshal.PtrToStringUTF8(ptr);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        AppendWordsJsonArray(sb, json);
                    }
                }

                return sb.ToString().Trim();
            }
            finally
            {
                TinyAsrNative.tinyasr_file_free(file);
            }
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

        lock (_engineLock)
        {
            UnloadCore();
        }

        _wakeSignal.Dispose();
    }

    private void WorkerLoop()
    {
        var gate = new SpeechActivityGate();
        var normalizer = new SpeechGainNormalizer();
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
                normalizer.Reset();
                lastPartial = string.Empty;
                utteranceWatch = null;
                lastChangeWatch = null;
            }

            while (!_stopWorker && _audioQueue.TryDequeue(out var chunk))
            {
                gate.Process(chunk, out _);

                // Boost quiet speech ONLY while the activity gate is open; feed raw silence unmodified
                // so Silero VAD and TinyASR's neural End-of-Turn head see continuous, unboosted timing.
                var toSend = gate.IsOpen
                    ? normalizer.Process(chunk, gate.OpenThreshold)
                    : chunk;

                List<SpeechRecognitionEvent>? emitted = null;

                lock (_engineLock)
                {
                    if (_session == IntPtr.Zero)
                    {
                        break;
                    }

                    var jsonPtr = TinyAsrNative.tinyasr_session_push(_session, toSend, (nuint)toSend.Length);
                    var json = jsonPtr == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(jsonPtr);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        emitted = ParseSessionEvents(json, ref lastPartial, ref utteranceWatch, ref lastChangeWatch);
                    }
                }

                if (emitted is null)
                {
                    continue;
                }

                foreach (var ev in emitted)
                {
                    try
                    {
                        Recognized?.Invoke(ev);
                    }
                    catch
                    {
                        // Do not allow subscriber exceptions to terminate the ASR worker thread.
                    }
                }
            }
        }
    }

    private static List<SpeechRecognitionEvent>? ParseSessionEvents(
        string json,
        ref string lastPartial,
        ref Stopwatch? utteranceWatch,
        ref Stopwatch? lastChangeWatch)
    {
        List<SpeechRecognitionEvent>? results = null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("type", out var typeProp))
                {
                    continue;
                }

                var type = typeProp.GetString();
                if (string.Equals(type, "commit", StringComparison.Ordinal))
                {
                    var text = item.TryGetProperty("words", out var wordsEl)
                        ? JoinWords(wordsEl)
                        : string.Empty;

                    if (!string.IsNullOrEmpty(text))
                    {
                        var latency = lastChangeWatch?.ElapsedMilliseconds ?? utteranceWatch?.ElapsedMilliseconds ?? 0;
                        results ??= new List<SpeechRecognitionEvent>(2);
                        results.Add(new SpeechRecognitionEvent(text, IsFinal: true, LatencyMs: latency));
                    }

                    lastPartial = string.Empty;
                    utteranceWatch = null;
                    lastChangeWatch = null;
                }
                else if (string.Equals(type, "partial", StringComparison.Ordinal))
                {
                    var sb = new StringBuilder();
                    if (item.TryGetProperty("open", out var openEl))
                    {
                        AppendWords(sb, openEl);
                    }

                    if (item.TryGetProperty("tail", out var tailEl))
                    {
                        AppendWords(sb, tailEl);
                    }

                    var text = sb.ToString().Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        utteranceWatch ??= Stopwatch.StartNew();
                        if (!string.Equals(text, lastPartial, StringComparison.Ordinal))
                        {
                            lastPartial = text;
                            lastChangeWatch = Stopwatch.StartNew();
                            results ??= new List<SpeechRecognitionEvent>(2);
                            results.Add(new SpeechRecognitionEvent(text, IsFinal: false, LatencyMs: utteranceWatch.ElapsedMilliseconds));
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore malformed JSON chunks rather than crashing the worker thread.
        }

        return results;
    }

    private static string JoinWords(JsonElement wordsElement)
    {
        var sb = new StringBuilder();
        AppendWords(sb, wordsElement);
        return sb.ToString().Trim();
    }

    private static void AppendWordsJsonArray(StringBuilder sb, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                AppendWords(sb, doc.RootElement);
            }
        }
        catch
        {
            // Ignore malformed piece JSON.
        }
    }

    private static void AppendWords(StringBuilder sb, JsonElement wordsElement)
    {
        if (wordsElement.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var word in wordsElement.EnumerateArray())
        {
            if (!word.TryGetProperty("text", out var textEl))
            {
                continue;
            }

            var piece = textEl.GetString();
            if (string.IsNullOrEmpty(piece))
            {
                continue;
            }

            var join = word.TryGetProperty("join", out var joinEl) && joinEl.ValueKind == JsonValueKind.True;
            if (!join && sb.Length > 0 && !char.IsWhiteSpace(sb[^1]))
            {
                sb.Append(' ');
            }

            sb.Append(piece);
        }
    }

    private static void BuildContextStrings(
        IReadOnlyList<string>? hotwordPhrases,
        IReadOnlyList<string>? wakePhrases,
        out string? title,
        out string? description)
    {
        var titleTerms = new List<string>();
        var descPhrases = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (wakePhrases is not null)
        {
            foreach (var raw in wakePhrases)
            {
                var cleaned = CleanContextEntry(raw);
                if (cleaned.Length > 0 && seen.Add(cleaned))
                {
                    titleTerms.Add(cleaned);
                }
            }
        }

        if (hotwordPhrases is not null)
        {
            foreach (var raw in hotwordPhrases)
            {
                var cleaned = CleanContextEntry(raw);
                if (cleaned.Length == 0 || !seen.Add(cleaned))
                {
                    continue;
                }

                // Single distinctive terms go into the high-priority `title` slot; multi-word phrases go into `description`.
                if (!cleaned.Contains(' '))
                {
                    titleTerms.Add(cleaned);
                }
                else
                {
                    descPhrases.Add(cleaned);
                }
            }
        }

        title = titleTerms.Count > 0 ? string.Join(", ", titleTerms) : null;
        description = descPhrases.Count > 0 ? string.Join(", ", descPhrases) : null;
    }

    private static string CleanContextEntry(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var value = raw.Trim();
        // Strip legacy sherpa-onnx weight suffixes like "CALLING :2.0" if any caller passes them.
        var colonIdx = value.IndexOf(':');
        if (colonIdx > 0)
        {
            value = value[..colonIdx].Trim();
        }

        return value;
    }

    private static IntPtr CreateSessionLocked(
        IntPtr models,
        string? contextTitle,
        string? contextDescription,
        out bool contextActive)
    {
        var err = new byte[512];
        var session = TinyAsrNative.tinyasr_session_new(models, DefaultLanguage, IntPtr.Zero, DefaultBeam, lowCpu: 0, err, (nuint)err.Length);
        contextActive = false;

        if (session == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        if (!string.IsNullOrEmpty(contextTitle) || !string.IsNullOrEmpty(contextDescription))
        {
            TinyAsrNative.tinyasr_session_set_context(session, contextTitle, contextDescription, null, DefaultContextScore);
            contextActive = true;
        }

        return session;
    }

    private void RecreateSessionLocked()
    {
        if (_models == IntPtr.Zero)
        {
            return;
        }

        if (_session != IntPtr.Zero)
        {
            TinyAsrNative.tinyasr_session_free(_session);
            _session = IntPtr.Zero;
        }

        var nextSession = CreateSessionLocked(_models, _contextTitle, _contextDescription, out var contextActive);
        _session = nextSession;
        _isHotwordsActive = contextActive;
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

        // Always free the session BEFORE freeing the models it borrows.
        if (_session != IntPtr.Zero)
        {
            TinyAsrNative.tinyasr_session_free(_session);
            _session = IntPtr.Zero;
        }

        if (_models != IntPtr.Zero)
        {
            TinyAsrNative.tinyasr_free(_models);
            _models = IntPtr.Zero;
        }

        _contextTitle = null;
        _contextDescription = null;
    }

    private void DrainAudioQueue()
    {
        while (_audioQueue.TryDequeue(out _))
        {
        }
    }
}
