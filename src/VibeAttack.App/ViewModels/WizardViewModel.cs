using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VibeAttack.App.Helpers;
using VibeAttack.App.Models;
using VibeAttack.Core.Config;
using VibeAttack.Core.Engine;
using VibeAttack.Core.Input;
using VibeAttack.Core.Matching;
using VibeAttack.Core.Paths;
using VibeAttack.Core.Speech;

namespace VibeAttack.App.ViewModels;

public sealed partial class WizardViewModel : ViewModelBase, IDisposable
{
    private readonly PortablePaths _paths;
    private readonly ModelManager _modelManager;
    private readonly VoiceMacroController _controller;
    private readonly Action _onFinished;
    private readonly Action? _onCancelled;
    private readonly DispatcherTimer _levelTimer;

    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _listenCts;
    private bool _suppressMicChange;
    private bool _disposed;
    private long _lastLatencyMs;

    public WizardViewModel(
        PortablePaths paths,
        ModelManager modelManager,
        VoiceMacroController controller,
        bool canCancel,
        Action onFinished,
        Action? onCancelled = null)
    {
        _paths = paths;
        _modelManager = modelManager;
        _controller = controller;
        _onFinished = onFinished;
        _onCancelled = onCancelled;
        CanCancel = canCancel;

        var cfg = _controller.Config;
        _wakePhrasesText = string.Join(", ", cfg.WakePhrases);
        _selectedOpenerKey = string.IsNullOrWhiteSpace(cfg.StratagemOpenerKey)
            ? "LeftCtrl"
            : cfg.StratagemOpenerKey;
        _selectedOpenerMode = cfg.StratagemOpenerMode;
        _openerDelayMs = cfg.OpenerDelayMs;
        _keyDwellMs = cfg.KeyDwellMs;
        _keyGapMs = cfg.KeyGapMs;

        OpenerKeys = new ObservableCollection<string>(KeyCodeParser.CommonOpenerKeys);
        if (!OpenerKeys.Contains(_selectedOpenerKey, StringComparer.OrdinalIgnoreCase))
        {
            OpenerKeys.Insert(0, _selectedOpenerKey);
        }

        OpenerModes = new ObservableCollection<OpenerMode> { OpenerMode.Tap, OpenerMode.Hold, OpenerMode.None };
        Microphones = new ObservableCollection<MicrophoneOption>();

        _modelPathDisplay = _paths.ResolvePath(cfg.ModelDirectory);
        _downloadStatusText = string.Empty;
        _downloadDetailText = string.Empty;
        _liveTranscript = "Waiting for speech...";
        _testStatusMessage = "Ready to test";

        _levelTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _levelTimer.Tick += OnLevelTimerTick;

        _controller.PartialTranscriptChanged += OnPartialTranscriptChanged;
        _controller.LogEntryAdded += OnLogEntryAdded;
        _controller.CommandMatched += OnCommandMatched;
        _controller.StatusChanged += OnControllerStatusChanged;

        RefreshMicrophones();
        RefreshModelStatus();
        RefreshEnvironmentStatus();
        EnterStep(0);
    }

    public bool CanCancel { get; }

    public ObservableCollection<MicrophoneOption> Microphones { get; }
    public ObservableCollection<string> OpenerKeys { get; }
    public ObservableCollection<OpenerMode> OpenerModes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1))]
    [NotifyPropertyChangedFor(nameof(IsStep2))]
    [NotifyPropertyChangedFor(nameof(IsStep3))]
    [NotifyPropertyChangedFor(nameof(IsStep4))]
    [NotifyPropertyChangedFor(nameof(StepHeaderText))]
    [NotifyPropertyChangedFor(nameof(StepTitle))]
    [NotifyPropertyChangedFor(nameof(StepSubtitle))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(ShowNextButton))]
    [NotifyPropertyChangedFor(nameof(ShowFinishButton))]
    [NotifyPropertyChangedFor(nameof(Step1Bg))]
    [NotifyPropertyChangedFor(nameof(Step2Bg))]
    [NotifyPropertyChangedFor(nameof(Step3Bg))]
    [NotifyPropertyChangedFor(nameof(Step4Bg))]
    private int _currentStep;

    public bool IsStep1 => CurrentStep == 0;
    public bool IsStep2 => CurrentStep == 1;
    public bool IsStep3 => CurrentStep == 2;
    public bool IsStep4 => CurrentStep == 3;
    public bool CanGoBack => CurrentStep > 0 && !IsDownloading;
    public bool CanGoNext => CurrentStep < 3 && !IsDownloading;
    public bool ShowNextButton => CurrentStep < 3;
    public bool ShowFinishButton => CurrentStep == 3;

    public string StepHeaderText => $"Step {CurrentStep + 1} of 4";

    public string StepTitle => CurrentStep switch
    {
        0 => "Select Your Microphone",
        1 => "Voice Recognition Model",
        2 => "Game & System Setup",
        _ => "Live Voice Test"
    };

    public string StepSubtitle => CurrentStep switch
    {
        0 => "Choose your headset or desk mic and speak normally to confirm the input meter responds.",
        1 => "Vibe Attack runs 100% locally offline using Telegram TinyASR INT4 + Silero VAD (~34 MB download).",
        2 => "Configure your wake words, stratagem opener key, timings, and verify OS key injection readiness.",
        _ => "Test voice matching safely — no keys will be sent to any game during this check."
    };

    public IBrush Step1Bg => GetStepDotBrush(0);
    public IBrush Step2Bg => GetStepDotBrush(1);
    public IBrush Step3Bg => GetStepDotBrush(2);
    public IBrush Step4Bg => GetStepDotBrush(3);

    private IBrush GetStepDotBrush(int index)
    {
        if (index == CurrentStep) return SolidColorBrush.Parse("#EAB308").ToImmutable();
        if (index < CurrentStep) return StatusBrushes.SuccessText;
        return SolidColorBrush.Parse("#3A4156").ToImmutable();
    }

    // Step 1: Microphone
    [ObservableProperty]
    private MicrophoneOption? _selectedMicrophone;

    [ObservableProperty]
    private double _micLevel;

    [ObservableProperty]
    private string? _micError;

    partial void OnSelectedMicrophoneChanged(MicrophoneOption? value)
    {
        if (_suppressMicChange || !IsStep1)
        {
            return;
        }

        StartStep1Preview();
    }

    // Step 2: Voice Model
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsModelDownload))]
    [NotifyPropertyChangedFor(nameof(ModelBadgeText))]
    [NotifyPropertyChangedFor(nameof(ModelBadgeBg))]
    [NotifyPropertyChangedFor(nameof(ModelBadgeFg))]
    [NotifyPropertyChangedFor(nameof(ModelBadgeBorder))]
    private bool _isModelInstalled;

    public bool NeedsModelDownload => !IsModelInstalled;

    [ObservableProperty]
    private string _modelPathDisplay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(CanStartDownload))]
    private bool _isDownloading;

    public bool CanStartDownload => !IsDownloading;

    [ObservableProperty]
    private double _downloadProgressPercent;

    [ObservableProperty]
    private bool _isDownloadIndeterminate;

    [ObservableProperty]
    private string _downloadStatusText;

    [ObservableProperty]
    private string _downloadDetailText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadError))]
    private string? _downloadError;

    public bool HasDownloadError => !string.IsNullOrWhiteSpace(DownloadError);

    public string ModelBadgeText => IsModelInstalled ? "Installed" : "Not Installed";
    public IBrush ModelBadgeBg => IsModelInstalled ? StatusBrushes.SuccessBg : StatusBrushes.WarningBg;
    public IBrush ModelBadgeFg => IsModelInstalled ? StatusBrushes.SuccessText : StatusBrushes.WarningText;
    public IBrush ModelBadgeBorder => IsModelInstalled ? StatusBrushes.SuccessBorder : StatusBrushes.WarningBorder;

    // Step 3: Game & System Setup
    [ObservableProperty]
    private string _wakePhrasesText;

    [ObservableProperty]
    private string _selectedOpenerKey;

    [ObservableProperty]
    private OpenerMode _selectedOpenerMode;

    [ObservableProperty]
    private decimal? _openerDelayMs;

    [ObservableProperty]
    private decimal? _keyDwellMs;

    [ObservableProperty]
    private decimal? _keyGapMs;

    [ObservableProperty]
    private string _inputStatusBadgeText = "Checking";

    [ObservableProperty]
    private string _inputStatusSummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFixInstructions))]
    private string? _inputStatusFixInstructions;

    public bool HasFixInstructions => !string.IsNullOrWhiteSpace(InputStatusFixInstructions);

    [ObservableProperty]
    private IBrush _inputStatusBg = StatusBrushes.NeutralBg;

    [ObservableProperty]
    private IBrush _inputStatusFg = StatusBrushes.NeutralText;

    [ObservableProperty]
    private IBrush _inputStatusBorder = StatusBrushes.NeutralBorder;

    // Step 4: Live Voice Test
    [ObservableProperty]
    private string _liveTranscript;

    [ObservableProperty]
    private string _testStatusMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestError))]
    private string? _testError;

    public bool HasTestError => !string.IsNullOrWhiteSpace(TestError);

    [ObservableProperty]
    private bool _hasLastMatch;

    [ObservableProperty]
    private bool _hasLastMiss;

    [ObservableProperty]
    private string _lastMissBadgeText = string.Empty;

    [ObservableProperty]
    private string _lastMissSummary = string.Empty;

    [ObservableProperty]
    private string _lastMissDetail = string.Empty;

    [ObservableProperty]
    private string _lastMatchCommandName = string.Empty;

    [ObservableProperty]
    private string _lastMatchHeardText = string.Empty;

    [ObservableProperty]
    private string _lastMatchScoreText = string.Empty;

    [ObservableProperty]
    private string _lastMatchLatencyText = string.Empty;

    [ObservableProperty]
    private string _lastMatchKeysPreview = string.Empty;

    [ObservableProperty]
    private bool _isTestListening;

    [RelayCommand]
    private void RefreshMicrophones()
    {
        try
        {
            _suppressMicChange = true;
            var currentSelection = SelectedMicrophone?.DeviceName ?? _controller.Config.AudioDeviceName;

            Microphones.Clear();
            Microphones.Add(new MicrophoneOption(MicrophoneOption.SystemDefaultLabel, null, true));

            foreach (var device in _controller.ListMicrophones())
            {
                var label = device.IsDefault ? $"{device.Name} (Default)" : device.Name;
                Microphones.Add(new MicrophoneOption(label, device.Name, device.IsDefault));
            }

            SelectedMicrophone = Microphones.FirstOrDefault(m =>
                                     currentSelection is null
                                         ? m.DeviceName is null
                                         : string.Equals(m.DeviceName, currentSelection, StringComparison.OrdinalIgnoreCase))
                                 ?? Microphones.FirstOrDefault();

            MicError = null;
        }
        catch (Exception ex)
        {
            MicError = $"Failed to list microphones: {ex.Message}";
        }
        finally
        {
            _suppressMicChange = false;
        }

        if (IsStep1)
        {
            StartStep1Preview();
        }
    }

    [RelayCommand]
    private async Task DownloadModelAsync()
    {
        if (IsDownloading)
        {
            return;
        }

        DownloadError = null;
        IsDownloading = true;
        IsDownloadIndeterminate = true;
        DownloadProgressPercent = 0;
        DownloadStatusText = "Preparing download...";
        DownloadDetailText = string.Empty;

        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        var progress = new Progress<ModelDownloadProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                DownloadStatusText = FormatStage(p.Stage);
                if (p.TotalBytes is > 0)
                {
                    IsDownloadIndeterminate = false;
                    var pct = Math.Clamp((double)p.BytesReceived / p.TotalBytes.Value * 100.0, 0.0, 100.0);
                    DownloadProgressPercent = pct;
                    DownloadDetailText = $"{FormatMegabytes(p.BytesReceived)} / {FormatMegabytes(p.TotalBytes.Value)} ({pct:0}%)";
                }
                else
                {
                    IsDownloadIndeterminate = true;
                    DownloadDetailText = p.BytesReceived > 0 ? FormatMegabytes(p.BytesReceived) : string.Empty;
                }
            });
        });

        try
        {
            _paths.EnsureDirectories();
            await _modelManager.DownloadAndInstallAsync(_paths.ModelsDirectory, progress, _downloadCts.Token);
            RefreshModelStatus();
            DownloadProgressPercent = 100;
            IsDownloadIndeterminate = false;
            DownloadStatusText = IsModelInstalled ? "Voice model installed and verified." : "Download finished, but model files were not found.";
            DownloadDetailText = IsModelInstalled ? "Ready for offline recognition." : string.Empty;
        }
        catch (OperationCanceledException)
        {
            DownloadStatusText = "Download cancelled.";
            DownloadDetailText = string.Empty;
            IsDownloadIndeterminate = false;
            DownloadProgressPercent = 0;
        }
        catch (Exception ex)
        {
            DownloadError = ex.Message;
            DownloadStatusText = "Download failed.";
            DownloadDetailText = string.Empty;
            IsDownloadIndeterminate = false;
        }
        finally
        {
            IsDownloading = false;
        }
    }

    [RelayCommand]
    private void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    [RelayCommand]
    private void RecheckEnvironment()
    {
        RefreshEnvironmentStatus();
    }

    [RelayCommand]
    private async Task RestartVoiceTestAsync()
    {
        HasLastMatch = false;
        HasLastMiss = false;
        LiveTranscript = "Waiting for speech...";
        TestError = null;
        await StartStep4RecognitionTestAsync();
    }

    [RelayCommand]
    private void Back()
    {
        if (!CanGoBack)
        {
            return;
        }

        EnterStep(CurrentStep - 1);
    }

    [RelayCommand]
    private void Next()
    {
        if (!CanGoNext)
        {
            return;
        }

        EnterStep(CurrentStep + 1);
    }

    [RelayCommand]
    private void Finish()
    {
        StopStepActivities();

        var updated = BuildUpdatedConfig(markWizardCompleted: true);
        _controller.UpdateConfig(updated, save: true);
        _onFinished();
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!CanCancel)
        {
            return;
        }

        StopStepActivities();
        _onCancelled?.Invoke();
    }

    private void EnterStep(int step)
    {
        if (CurrentStep == 0 && step != 0)
        {
            _levelTimer.Stop();
            try { _controller.StopMicPreview(); } catch { }
            MicLevel = 0;
        }

        if (CurrentStep == 3 && step != 3)
        {
            StopStep4Listening();
        }

        CurrentStep = step;

        switch (step)
        {
            case 0:
                StartStep1Preview();
                break;
            case 1:
                RefreshModelStatus();
                break;
            case 2:
                RefreshEnvironmentStatus();
                break;
            case 3:
                _ = StartStep4RecognitionTestAsync();
                break;
        }
    }

    private void StartStep1Preview()
    {
        try
        {
            MicError = null;
            _controller.StartMicPreview(SelectedMicrophone?.DeviceName);
            if (!_levelTimer.IsEnabled)
            {
                _levelTimer.Start();
            }
        }
        catch (Exception ex)
        {
            MicError = $"Could not open microphone: {ex.Message}";
            _levelTimer.Stop();
            MicLevel = 0;
        }
    }

    private async Task StartStep4RecognitionTestAsync()
    {
        StopStep4Listening();

        TestError = null;
        LiveTranscript = "Waiting for speech...";
        IsTestListening = false;

        RefreshModelStatus();
        if (!IsModelInstalled)
        {
            TestStatusMessage = "Voice model not installed";
            TestError = "Go back to Step 2 to download the voice model before running the live voice test.";
            return;
        }

        var draft = BuildUpdatedConfig(markWizardCompleted: _controller.Config.WizardCompleted);
        _controller.UpdateConfig(draft, save: false);

        TestStatusMessage = "Loading voice model...";
        _listenCts = new CancellationTokenSource();

        try
        {
            await _controller.StartListeningAsync(recognitionOnly: true, _listenCts.Token);
            IsTestListening = true;
            TestStatusMessage = "Listening (test mode — no keys will fire)";
            if (!_levelTimer.IsEnabled)
            {
                _levelTimer.Start();
            }
        }
        catch (OperationCanceledException)
        {
            TestStatusMessage = "Test stopped.";
        }
        catch (Exception ex)
        {
            IsTestListening = false;
            TestStatusMessage = "Could not start voice test";
            TestError = ex.Message;
        }
    }

    private void StopStep4Listening()
    {
        _listenCts?.Cancel();
        _listenCts?.Dispose();
        _listenCts = null;
        _levelTimer.Stop();
        MicLevel = 0;

        try { _controller.StopListening(); } catch { }
        IsTestListening = false;
    }

    private void StopStepActivities()
    {
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = null;

        _listenCts?.Cancel();
        _listenCts?.Dispose();
        _listenCts = null;

        _levelTimer.Stop();
        MicLevel = 0;

        try { _controller.StopMicPreview(); } catch { }
        try { _controller.StopListening(); } catch { }
    }

    private void RefreshModelStatus()
    {
        var resolvedPath = _paths.ResolvePath(_controller.Config.ModelDirectory);
        ModelPathDisplay = resolvedPath;
        IsModelInstalled = _modelManager.IsModelInstalled(resolvedPath);
    }

    private void RefreshEnvironmentStatus()
    {
        var status = _controller.InputStatus;
        InputStatusSummary = status.Summary;
        InputStatusFixInstructions = status.FixInstructions;

        if (!status.IsReady)
        {
            InputStatusBadgeText = "Action Needed";
            InputStatusBg = StatusBrushes.DangerBg;
            InputStatusFg = StatusBrushes.DangerText;
            InputStatusBorder = StatusBrushes.DangerBorder;
        }
        else if (status.IsWarningOnly)
        {
            InputStatusBadgeText = "Warning";
            InputStatusBg = StatusBrushes.WarningBg;
            InputStatusFg = StatusBrushes.WarningText;
            InputStatusBorder = StatusBrushes.WarningBorder;
        }
        else
        {
            InputStatusBadgeText = "Ready";
            InputStatusBg = StatusBrushes.SuccessBg;
            InputStatusFg = StatusBrushes.SuccessText;
            InputStatusBorder = StatusBrushes.SuccessBorder;
        }
    }

    private AppConfig BuildUpdatedConfig(bool markWizardCompleted)
    {
        var cfg = _controller.Config.Clone();
        cfg.AudioDeviceName = SelectedMicrophone?.DeviceName;

        var parsedWake = WakePhrasesText
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        cfg.WakePhrases = parsedWake.Count > 0 ? parsedWake : new List<string> { "calling", "requesting" };
        cfg.StratagemOpenerKey = string.IsNullOrWhiteSpace(SelectedOpenerKey) ? "LeftCtrl" : SelectedOpenerKey;
        cfg.StratagemOpenerMode = SelectedOpenerMode;
        cfg.OpenerDelayMs = Math.Clamp((int)(OpenerDelayMs ?? 60), 10, 500);
        cfg.KeyDwellMs = Math.Clamp((int)(KeyDwellMs ?? 40), 15, 250);
        cfg.KeyGapMs = Math.Clamp((int)(KeyGapMs ?? 40), 15, 250);
        cfg.WizardCompleted = markWizardCompleted;

        return cfg;
    }

    private void OnLevelTimerTick(object? sender, EventArgs e)
    {
        var level = _controller.CurrentMicLevel;
        // Gentle perceptual boost so quiet speech still reads clearly on a 0..100 meter.
        var scaled = Math.Clamp(Math.Sqrt(Math.Max(0f, level)) * 180.0, 0.0, 100.0);
        MicLevel = scaled;
    }

    private void OnPartialTranscriptChanged(string text)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !IsStep4) return;
            LiveTranscript = string.IsNullOrWhiteSpace(text) ? "Waiting for speech..." : text;
        });
    }

    private void OnLogEntryAdded(RecognitionLogEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !IsStep4) return;
            _lastLatencyMs = entry.LatencyMs;
            if (!string.IsNullOrWhiteSpace(entry.HeardText))
            {
                LiveTranscript = entry.HeardText;
            }

            if (entry.Status == MatchStatus.Matched && HasLastMatch && entry.LatencyMs > 0)
            {
                LastMatchLatencyText = $"{entry.LatencyMs} ms";
            }
            else if (entry.Status is MatchStatus.NoWakePhrase or MatchStatus.BelowThreshold)
            {
                HasLastMatch = false;
                HasLastMiss = true;

                if (entry.Status == MatchStatus.NoWakePhrase)
                {
                    LastMissBadgeText = "NO WAKE PHRASE";
                    LastMissSummary = $"Heard \"{entry.HeardText}\"";
                    LastMissDetail = "Start with one of your wake phrases (e.g. \"Calling ...\" or \"Requesting ...\").";
                }
                else
                {
                    LastMissBadgeText = "NOT MATCHED";
                    LastMissSummary = $"Heard \"{entry.HeardText}\"";
                    LastMissDetail = entry.MatchedCommandName is not null
                        ? $"Closest: {entry.MatchedCommandName} ({entry.Score * 100:0}%) — below threshold."
                        : "No matching command found.";
                }
            }
        });
    }

    private void OnCommandMatched(MatchResult result)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !IsStep4 || result.Status != MatchStatus.Matched || result.MatchedCommand is null)
            {
                return;
            }

            var cfg = BuildUpdatedConfig(markWizardCompleted: _controller.Config.WizardCompleted);
            HasLastMiss = false;
            HasLastMatch = true;
            LastMatchCommandName = result.MatchedCommand.Name;
            LastMatchHeardText = result.NormalizedTranscript;
            LastMatchScoreText = $"{result.Score * 100:0}%";
            LastMatchLatencyText = _lastLatencyMs > 0 ? $"{_lastLatencyMs} ms" : "< 1 ms";
            LastMatchKeysPreview = result.MatchedCommand.FormatKeys(cfg.StratagemOpenerKey, cfg.StratagemOpenerMode);
        });
    }

    private void OnControllerStatusChanged(ControllerStatus status)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !IsStep4) return;

            IsTestListening = status == ControllerStatus.Listening;
            TestStatusMessage = status switch
            {
                ControllerStatus.LoadingModel => "Loading voice model...",
                ControllerStatus.Listening => "Listening (test mode — no keys will fire)",
                ControllerStatus.Error => "Error starting voice test",
                _ => "Stopped"
            };

            if (status == ControllerStatus.Error && !string.IsNullOrWhiteSpace(_controller.LastError))
            {
                TestError = _controller.LastError;
            }
        });
    }

    private static string FormatStage(string stage)
    {
        if (string.IsNullOrWhiteSpace(stage)) return "Working...";
        var lower = stage.ToLowerInvariant();
        if (lower.Contains("verif") || lower.Contains("sha")) return "Verifying SHA-256 checksum...";
        if (lower.Contains("extract")) return "Extracting voice model...";
        if (lower.Contains("download")) return "Downloading voice model...";
        return stage;
    }

    private static string FormatMegabytes(long bytes) => $"{bytes / (1024.0 * 1024.0):0.0} MB";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopStepActivities();

        _controller.PartialTranscriptChanged -= OnPartialTranscriptChanged;
        _controller.LogEntryAdded -= OnLogEntryAdded;
        _controller.CommandMatched -= OnCommandMatched;
        _controller.StatusChanged -= OnControllerStatusChanged;
    }
}
