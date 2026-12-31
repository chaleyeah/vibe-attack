using System.Text;
using VibeAttack.Core.Audio;
using VibeAttack.Core.Config;
using VibeAttack.Core.Input;
using VibeAttack.Core.Matching;
using VibeAttack.Core.Paths;
using VibeAttack.Core.Profiles;
using VibeAttack.Core.Speech;

namespace VibeAttack.Core.Engine;

public enum ControllerStatus
{
    Stopped,
    LoadingModel,
    Listening,
    Error
}

public sealed record RecognitionLogEntry(
    DateTime Timestamp,
    string HeardText,
    MatchStatus Status,
    string? MatchedCommandName,
    double Score,
    long LatencyMs,
    string? KeysSummary);

public sealed class VoiceMacroController : IDisposable
{
    private readonly PortablePaths _paths;
    private readonly ConfigStore _configStore;
    private readonly ProfileStore _profileStore;
    private readonly ModelManager _modelManager;
    private readonly IAudioCapture _audio;
    private readonly ISpeechEngine _speech;
    private readonly IKeyInjector _injector;
    private readonly MacroExecutor _executor;
    private readonly RecognitionLogStore _logStore;
    private readonly CommandMatcher _matcher = new();
    private readonly object _stateLock = new();

    private ControllerStatus _status = ControllerStatus.Stopped;
    private string? _lastError;
    private AppConfig _config;
    private MacroProfile? _activeProfile;
    private IReadOnlyList<MacroCommand> _commands = [];
    private string? _loadedModelDir;
    private string? _loadedHotwordsSignature;
    private bool _recognitionOnlyMode;
    private bool _disposed;

    public VoiceMacroController(
        PortablePaths paths,
        ConfigStore configStore,
        ProfileStore profileStore,
        ModelManager modelManager,
        IAudioCapture audio,
        ISpeechEngine speech,
        IKeyInjector injector)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _modelManager = modelManager ?? throw new ArgumentNullException(nameof(modelManager));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _speech = speech ?? throw new ArgumentNullException(nameof(speech));
        _injector = injector ?? throw new ArgumentNullException(nameof(injector));
        _executor = new MacroExecutor(_injector);
        _logStore = new RecognitionLogStore(_paths);

        _config = _configStore.Load();
        TryLoadActiveProfile(_config.ActiveProfile);

        _audio.AudioChunkReceived += OnAudioChunk;
        _speech.Recognized += OnSpeechRecognized;
    }

    public ControllerStatus Status
    {
        get
        {
            lock (_stateLock)
            {
                return _status;
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (_stateLock)
            {
                return _lastError;
            }
        }
    }

    public AppConfig Config
    {
        get
        {
            lock (_stateLock)
            {
                return _config.Clone();
            }
        }
    }

    public MacroProfile? ActiveProfile
    {
        get
        {
            lock (_stateLock)
            {
                return _activeProfile;
            }
        }
    }

    public float CurrentMicLevel => _audio.CurrentLevel;

    public InputEnvironmentStatus InputStatus => _injector.CheckEnvironment();

    public RecognitionLogStore LogStore => _logStore;

    public bool RecognitionOnlyMode
    {
        get
        {
            lock (_stateLock)
            {
                return _recognitionOnlyMode;
            }
        }
        set
        {
            lock (_stateLock)
            {
                _recognitionOnlyMode = value;
            }
        }
    }

    public event Action<ControllerStatus>? StatusChanged;

    public event Action<string>? PartialTranscriptChanged;

    public event Action<RecognitionLogEntry>? LogEntryAdded;

    public event Action<MatchResult>? CommandMatched;

    public IReadOnlyList<AudioDeviceInfo> ListMicrophones() => _audio.ListInputDevices();

    public void StartMicPreview(string? deviceName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _audio.Start(deviceName);
    }

    public void StopMicPreview()
    {
        if (_disposed)
        {
            return;
        }

        if (Status != ControllerStatus.Listening)
        {
            _audio.Stop();
        }
    }

    public async Task StartListeningAsync(bool recognitionOnly = false, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        AppConfig cfgSnapshot;
        IReadOnlyList<MacroCommand> commandsSnapshot;
        string modelDir;

        lock (_stateLock)
        {
            _recognitionOnlyMode = recognitionOnly;
            cfgSnapshot = _config.Clone();
            commandsSnapshot = _commands;
            modelDir = _paths.ResolvePath(cfgSnapshot.ModelDirectory);
        }

        SetStatus(ControllerStatus.LoadingModel, error: null);

        try
        {
            if (!_modelManager.IsModelInstalled(modelDir))
            {
                throw new FileNotFoundException($"Speech model is not installed at '{modelDir}'.");
            }

            var hotwords = BuildHotwords(cfgSnapshot.WakePhrases, commandsSnapshot);
            var hotwordsSig = string.Join('\n', hotwords.OrderBy(h => h, StringComparer.OrdinalIgnoreCase));

            if (!_speech.IsLoaded
                || !string.Equals(_loadedModelDir, modelDir, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(_loadedHotwordsSignature, hotwordsSig, StringComparison.Ordinal))
            {
                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    _speech.Load(modelDir, hotwords, cfgSnapshot.WakePhrases);
                }, ct).ConfigureAwait(false);

                _loadedModelDir = modelDir;
                _loadedHotwordsSignature = hotwordsSig;
            }
            else
            {
                _speech.Reset();
            }

            ct.ThrowIfCancellationRequested();

            _audio.Start(cfgSnapshot.AudioDeviceName);
            SetStatus(ControllerStatus.Listening, error: null);
        }
        catch (OperationCanceledException)
        {
            _audio.Stop();
            SetStatus(ControllerStatus.Stopped, error: null);
            throw;
        }
        catch (Exception ex)
        {
            _audio.Stop();
            SetStatus(ControllerStatus.Error, error: ex.Message);
            throw;
        }
    }

    public void StopListening()
    {
        if (_disposed)
        {
            return;
        }

        _audio.Stop();
        if (_speech.IsLoaded)
        {
            _speech.Reset();
        }

        PartialTranscriptChanged?.Invoke(string.Empty);
        SetStatus(ControllerStatus.Stopped, error: null);
    }

    public void SwitchMicrophone(string? deviceName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        AppConfig toSave;
        lock (_stateLock)
        {
            _config.AudioDeviceName = deviceName;
            toSave = _config.Clone();
        }

        try
        {
            _configStore.Save(toSave);
        }
        catch
        {
            // Non-fatal if config directory is read-only during mic switch.
        }

        if (_audio.IsCapturing || Status == ControllerStatus.Listening)
        {
            _audio.Start(deviceName);
        }
    }

    public void UpdateConfig(AppConfig config, bool save = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(config);

        var cloned = config.Clone();
        string? previousProfile;
        lock (_stateLock)
        {
            previousProfile = _config.ActiveProfile;
            _config = cloned;
        }

        if (save)
        {
            _configStore.Save(cloned);
        }

        if (!string.Equals(previousProfile, cloned.ActiveProfile, StringComparison.OrdinalIgnoreCase) ||
            _activeProfile is null)
        {
            TryLoadActiveProfile(cloned.ActiveProfile);
        }
    }

    public async Task TestCommandAsync(MacroCommand command, int delayMs = 0, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(command);

        var parsedKeys = ParseKeysOrThrow(command.Keys);
        if (delayMs > 0)
        {
            await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }

        var cfg = Config;
        KeyCode? opener = KeyCodeParser.TryParse(cfg.StratagemOpenerKey, out var openerKey)
            ? openerKey
            : null;

        await _executor.ExecuteNowAsync(
            parsedKeys,
            opener,
            cfg.StratagemOpenerMode,
            cfg.OpenerDelayMs,
            cfg.KeyDwellMs,
            cfg.KeyGapMs,
            ct).ConfigureAwait(false);
    }

    public string RunSelfCheck()
    {
        var sb = new StringBuilder();
        var cfg = Config;
        var modelDir = _paths.ResolvePath(cfg.ModelDirectory);
        var modelFiles = _modelManager.ResolveModelFiles(modelDir);
        var inputStatus = _injector.CheckEnvironment();

        sb.AppendLine($"Base directory: {_paths.BaseDirectory}");
        sb.AppendLine($"Config file: {_paths.ConfigFilePath} ({(_configStore.Exists() ? "found" : "defaults")})");
        sb.AppendLine($"Active profile: {cfg.ActiveProfile} ({(_activeProfile is null ? "not loaded" : $"{_activeProfile.Name}, {_commands.Count} commands")})");
        sb.AppendLine($"Model directory: {modelDir}");
        sb.AppendLine(modelFiles is null
            ? "Speech model: NOT INSTALLED"
            : $"Speech model: Ready ({Path.GetFileName(modelFiles.AsrModelPath)})");

        try
        {
            var mics = _audio.ListInputDevices();
            sb.AppendLine($"Microphones detected: {mics.Count}");
            foreach (var mic in mics)
            {
                var suffix = mic.IsDefault ? " [default]" : string.Empty;
                sb.AppendLine($"  - {mic.Name}{suffix}");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"Microphones check failed: {ex.Message}");
        }

        sb.AppendLine($"Input injector: {inputStatus.Summary}");
        if (!string.IsNullOrWhiteSpace(inputStatus.FixInstructions))
        {
            sb.AppendLine(inputStatus.FixInstructions);
        }

        return sb.ToString().TrimEnd();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _audio.AudioChunkReceived -= OnAudioChunk;
        _speech.Recognized -= OnSpeechRecognized;

        try
        {
            _audio.Stop();
        }
        catch
        {
            // Ignore shutdown errors.
        }

        _executor.Dispose();
    }

    private void OnAudioChunk(float[] chunk)
    {
        if (Status == ControllerStatus.Listening && _speech.IsLoaded)
        {
            _speech.FeedAudio(chunk);
        }
    }

    private void OnSpeechRecognized(SpeechRecognitionEvent ev)
    {
        if (Status != ControllerStatus.Listening)
        {
            return;
        }

        if (!ev.IsFinal)
        {
            PartialTranscriptChanged?.Invoke(ev.Text);
            return;
        }

        PartialTranscriptChanged?.Invoke(string.Empty);

        AppConfig cfg;
        IReadOnlyList<MacroCommand> commands;
        bool recognitionOnly;
        lock (_stateLock)
        {
            cfg = _config;
            commands = _commands;
            recognitionOnly = _recognitionOnlyMode;
        }

        var result = _matcher.Match(ev.Text, cfg.WakePhrases, commands, cfg.MatchThreshold);
        string? keysSummary = null;

        if (result.Status == MatchStatus.Matched && result.MatchedCommand is not null)
        {
            keysSummary = result.MatchedCommand.FormatKeys(cfg.StratagemOpenerKey, cfg.StratagemOpenerMode);
            CommandMatched?.Invoke(result);

            if (!recognitionOnly && TryParseKeys(result.MatchedCommand.Keys, out var keyCodes))
            {
                KeyCode? opener = KeyCodeParser.TryParse(cfg.StratagemOpenerKey, out var openerKey)
                    ? openerKey
                    : null;

                try
                {
                    _executor.Enqueue(
                        keyCodes,
                        opener,
                        cfg.StratagemOpenerMode,
                        cfg.OpenerDelayMs,
                        cfg.KeyDwellMs,
                        cfg.KeyGapMs);
                }
                catch (Exception ex)
                {
                    SetStatus(ControllerStatus.Error, ex.Message);
                }
            }
        }

        var entry = new RecognitionLogEntry(
            DateTime.Now,
            ev.Text,
            result.Status,
            result.MatchedCommand?.Name ?? result.BestCandidateName,
            result.Score,
            ev.LatencyMs,
            keysSummary);

        _logStore.Append(entry);
        LogEntryAdded?.Invoke(entry);
    }

    private void TryLoadActiveProfile(string profileName)
    {
        try
        {
            var profile = _profileStore.Load(profileName);
            var commands = profile.AllCommands();
            lock (_stateLock)
            {
                _activeProfile = profile;
                _commands = commands;
            }
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                _activeProfile = null;
                _commands = [];
                _lastError = $"Failed to load profile '{profileName}': {ex.Message}";
            }
        }
    }

    private void SetStatus(ControllerStatus status, string? error)
    {
        lock (_stateLock)
        {
            _status = status;
            _lastError = error;
        }

        StatusChanged?.Invoke(status);
    }

    private static List<string> BuildHotwords(IReadOnlyList<string> wakePhrases, IReadOnlyList<MacroCommand> commands)
    {
        var lines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var wake in wakePhrases)
        {
            var spoken = NormalizeForHotwords(wake);
            if (!string.IsNullOrEmpty(spoken))
            {
                lines.Add(spoken);
            }
        }

        // Distinctive single terms first (routed to TinyASR's high-priority title slot).
        string[] distinctiveWords =
        [
            "AUTOCANNON", "RAILCANNON", "RESUPPLY", "REINFORCE",
            "STALWART", "QUASAR", "EXOSUIT", "HELLBOMB",
            "ORBITAL", "EAGLE", "FLAMETHROWER", "RECOILLESS",
            "EMANCIPATOR", "RAILGUN", "NAPALM", "GATLING", "AIRSTRIKE",
            "MAELSTROM", "BUZZARD", "WASP", "LEVELLER", "STERILIZER",
            "MAXIGUN", "MELTAGUN", "CREMATOR", "BASTION", "LUMBERER",
            "SILO", "SPEARGUN", "EPOCH", "APEX", "NOVA",
            "HOVER", "WARP", "BREACHING", "DEFOLIATION",
            "BARRAGE", "MILLIMETER", "KILOGRAM"
        ];
        foreach (var word in distinctiveWords)
        {
            lines.Add(word);
        }

        foreach (var cmd in commands)
        {
            var spoken = NormalizeForHotwords(cmd.Phrase);
            if (!string.IsNullOrEmpty(spoken))
            {
                lines.Add(spoken);
            }
        }

        return lines.ToList();
    }

    private static string NormalizeForHotwords(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var lower = raw.ToLowerInvariant();
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\b380\s*(?:mm|millimeters?)?\b", "three eighty");
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\b120\s*(?:mm|millimeters?)?\b", "one twenty");
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\b110\s*(?:mm|millimeters?)?\b", "one ten");
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\b500\s*(?:kg|kilos?|kilograms?)?\b", "five hundred");
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\bfrv\b", "f r v");
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\bhmg\b", "h m g");
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\bsssd\b", "s s s d");
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\bc4\b", "c four");
        lower = System.Text.RegularExpressions.Regex.Replace(lower, @"\bk9\b", "k nine");

        var sb = new StringBuilder(lower.Length);
        var lastSpace = true;
        foreach (var ch in lower)
        {
            if (ch is >= 'a' and <= 'z')
            {
                sb.Append(char.ToUpperInvariant(ch));
                lastSpace = false;
            }
            else if (!lastSpace)
            {
                sb.Append(' ');
                lastSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static List<KeyCode> ParseKeysOrThrow(IReadOnlyList<string> rawKeys)
    {
        var parsed = new List<KeyCode>(rawKeys.Count);
        foreach (var raw in rawKeys)
        {
            if (!KeyCodeParser.TryParse(raw, out var key))
            {
                throw new FormatException($"Unknown key name '{raw}' in macro command.");
            }

            parsed.Add(key);
        }

        return parsed;
    }

    private static bool TryParseKeys(IReadOnlyList<string> rawKeys, out List<KeyCode> parsed)
    {
        parsed = new List<KeyCode>(rawKeys.Count);
        foreach (var raw in rawKeys)
        {
            if (!KeyCodeParser.TryParse(raw, out var key))
            {
                return false;
            }

            parsed.Add(key);
        }

        return true;
    }
}
