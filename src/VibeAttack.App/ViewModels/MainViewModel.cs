using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VibeAttack.App.Helpers;
using VibeAttack.App.Models;
using VibeAttack.Core.Config;
using VibeAttack.Core.Engine;
using VibeAttack.Core.Paths;
using VibeAttack.Core.Profiles;
using VibeAttack.Core.Speech;

namespace VibeAttack.App.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private const int MaxLogEntries = 500;

    private readonly PortablePaths _paths;
    private readonly ProfileStore _profileStore;
    private readonly ModelManager _modelManager;
    private readonly VoiceMacroController _controller;
    private readonly DispatcherTimer _levelTimer;

    private List<CommandItemViewModel> _allCommands = new();
    private readonly List<RecognitionLogEntry> _rawLogEntries = new();
    private CancellationTokenSource? _listenCts;
    private bool _suppressMicChange;
    private string? _dismissedBannerKey;
    private string? _currentBannerKey;
    private bool _disposed;

    public SettingsViewModel CreateSettingsViewModel() => new(_profileStore, _controller);

    public event Func<Task<bool>>? OpenSettingsRequested;

    public MainViewModel(
        PortablePaths paths,
        ProfileStore profileStore,
        ModelManager modelManager,
        VoiceMacroController controller,
        bool startInWizard)
    {
        _paths = paths;
        _profileStore = profileStore;
        _modelManager = modelManager;
        _controller = controller;

        Microphones = new ObservableCollection<MicrophoneOption>();
        FilteredCommands = new ObservableCollection<CommandItemViewModel>();
        RecognitionLog = new ObservableCollection<RecognitionLogItemViewModel>();

        _levelTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _levelTimer.Tick += OnLevelTimerTick;

        _controller.StatusChanged += OnStatusChanged;
        _controller.PartialTranscriptChanged += HandlePartialTranscriptChanged;
        _controller.LogEntryAdded += OnLogEntryAdded;

        ApplyStatus(_controller.Status);
        RefreshMicrophones();
        ReloadProfileCommands();
        RefreshBanner();

        if (startInWizard)
        {
            ActivateWizard(canCancel: false);
        }
        else
        {
            _levelTimer.Start();
        }
    }

    public ObservableCollection<MicrophoneOption> Microphones { get; }
    public ObservableCollection<CommandItemViewModel> FilteredCommands { get; }
    public ObservableCollection<RecognitionLogItemViewModel> RecognitionLog { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDashboardActive))]
    private bool _isWizardActive;

    public bool IsDashboardActive => !IsWizardActive;

    [ObservableProperty]
    private WizardViewModel? _wizard;

    // Status & toolbar
    [ObservableProperty]
    private string _statusText = "Stopped";

    [ObservableProperty]
    private IBrush _statusBg = StatusBrushes.NeutralBg;

    [ObservableProperty]
    private IBrush _statusFg = StatusBrushes.NeutralText;

    [ObservableProperty]
    private IBrush _statusBorder = StatusBrushes.NeutralBorder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListenButtonText))]
    [NotifyPropertyChangedFor(nameof(IsNotListening))]
    private bool _isListening;

    public bool IsNotListening => !IsListening;

    [ObservableProperty]
    private bool _isBusy;

    public string ListenButtonText => IsListening ? "Stop Listening" : (IsBusy ? "Loading..." : "Start Listening");

    [ObservableProperty]
    private MicrophoneOption? _selectedMicrophone;

    [ObservableProperty]
    private double _micLevel;

    partial void OnSelectedMicrophoneChanged(MicrophoneOption? value)
    {
        if (_suppressMicChange || IsWizardActive)
        {
            return;
        }

        try
        {
            _controller.SwitchMicrophone(value?.DeviceName);
        }
        catch (Exception ex)
        {
            ShowTransientErrorBanner("Microphone Error", ex.Message);
        }
    }

    // Banner
    [ObservableProperty]
    private bool _showBanner;

    [ObservableProperty]
    private string _bannerTitle = string.Empty;

    [ObservableProperty]
    private string _bannerMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBannerFix))]
    private string? _bannerFixInstructions;

    public bool HasBannerFix => !string.IsNullOrWhiteSpace(BannerFixInstructions);

    [ObservableProperty]
    private IBrush _bannerBg = StatusBrushes.WarningBg;

    [ObservableProperty]
    private IBrush _bannerFg = StatusBrushes.WarningText;

    [ObservableProperty]
    private IBrush _bannerBorder = StatusBrushes.WarningBorder;

    // Left pane (Profile & Commands)
    [ObservableProperty]
    private string _activeProfileName = "No Profile";

    [ObservableProperty]
    private string _activeProfileSubtitle = string.Empty;

    [ObservableProperty]
    private string _commandCountText = "0 commands";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    partial void OnSearchQueryChanged(string value)
    {
        ApplyCommandFilter();
    }

    [ObservableProperty]
    private bool _delayBeforeTest = true;

    [ObservableProperty]
    private string _wakeHintText = string.Empty;

    // Right pane (Live transcript & Log)
    [ObservableProperty]
    private string _partialTranscript = "Click Start Listening to begin offline voice control.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLogEmpty))]
    private int _logCount;

    public bool IsLogEmpty => LogCount == 0;

    [ObservableProperty]
    private string _logFooterHint = $"Auto-saved to ./logs/recognition-{DateTime.Now:yyyy-MM-dd}.log";

    [RelayCommand]
    private async Task ToggleListeningAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsListening)
        {
            StopListeningInternal();
            return;
        }

        if (!_modelManager.IsModelInstalled(_paths.ResolvePath(_controller.Config.ModelDirectory)))
        {
            _dismissedBannerKey = null;
            RefreshBanner();
            ShowTransientErrorBanner(
                "Voice Model Missing",
                "Run the Setup Wizard to download the offline speech recognition model.");
            return;
        }

        _dismissedBannerKey = null;
        _listenCts?.Cancel();
        _listenCts?.Dispose();
        _listenCts = new CancellationTokenSource();

        try
        {
            PartialTranscript = "Loading voice model...";
            await _controller.StartListeningAsync(recognitionOnly: false, _listenCts.Token);
            PartialTranscript = "Listening...";
        }
        catch (OperationCanceledException)
        {
            PartialTranscript = "Stopped.";
        }
        catch (Exception ex)
        {
            PartialTranscript = "Could not start listening.";
            ShowTransientErrorBanner("Start Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void RefreshMicrophones()
    {
        try
        {
            _suppressMicChange = true;
            var currentSelection = _controller.Config.AudioDeviceName;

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
        }
        catch (Exception ex)
        {
            ShowTransientErrorBanner("Microphone Error", ex.Message);
        }
        finally
        {
            _suppressMicChange = false;
        }
    }

    [RelayCommand]
    private async Task TestCommandAsync(CommandItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        try
        {
            var delayMs = DelayBeforeTest ? 3000 : 0;
            await _controller.TestCommandAsync(item.Command, delayMs);
        }
        catch (Exception ex)
        {
            ShowTransientErrorBanner("Test Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void SaveLog()
    {
        try
        {
            if (_rawLogEntries.Count == 0)
            {
                LogFooterHint = "No log entries to save yet.";
                return;
            }

            var savedPath = _controller.LogStore.SaveSnapshot(_rawLogEntries);
            LogFooterHint = $"Saved to logs/{Path.GetFileName(savedPath)}";
        }
        catch (Exception ex)
        {
            LogFooterHint = $"Save failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            var psi = OperatingSystem.IsWindows()
                ? new ProcessStartInfo(_paths.LogsDirectory) { UseShellExecute = true }
                : new ProcessStartInfo("xdg-open", _paths.LogsDirectory) { UseShellExecute = false };
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            LogFooterHint = $"Could not open logs folder: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ClearLog()
    {
        _rawLogEntries.Clear();
        RecognitionLog.Clear();
        LogCount = 0;
        LogFooterHint = $"Auto-saved to ./logs/recognition-{DateTime.Now:yyyy-MM-dd}.log";
    }

    [RelayCommand]
    private void DismissBanner()
    {
        _dismissedBannerKey = _currentBannerKey;
        ShowBanner = false;
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        if (OpenSettingsRequested is null)
        {
            return;
        }

        var saved = await OpenSettingsRequested.Invoke();
        if (saved)
        {
            ReloadProfileCommands();
            RefreshBanner();
        }
    }

    [RelayCommand]
    private void RunWizard()
    {
        StopListeningInternal();
        ActivateWizard(canCancel: true);
    }

    private void ActivateWizard(bool canCancel)
    {
        _levelTimer.Stop();
        MicLevel = 0;

        Wizard?.Dispose();
        Wizard = new WizardViewModel(
            _paths,
            _modelManager,
            _controller,
            canCancel,
            onFinished: ExitWizard,
            onCancelled: ExitWizard);
        IsWizardActive = true;
    }

    private void ExitWizard()
    {
        IsWizardActive = false;
        Wizard?.Dispose();
        Wizard = null;

        RefreshMicrophones();
        ReloadProfileCommands();
        _dismissedBannerKey = null;
        RefreshBanner();
        ApplyStatus(_controller.Status);
        PartialTranscript = "Click Start Listening to begin offline voice control.";
        _levelTimer.Start();
    }

    private void StopListeningInternal()
    {
        _listenCts?.Cancel();
        _listenCts?.Dispose();
        _listenCts = null;

        try { _controller.StopListening(); } catch { }
        PartialTranscript = "Stopped.";
    }

    private void ReloadProfileCommands()
    {
        var cfg = _controller.Config;
        var profile = _controller.ActiveProfile;

        if (profile is null)
        {
            ActiveProfileName = cfg.ActiveProfile;
            ActiveProfileSubtitle = "Profile not loaded";
            _allCommands = new List<CommandItemViewModel>();
            FilteredCommands.Clear();
            CommandCountText = "0 commands";
            WakeHintText = FormatWakeHint(cfg.WakePhrases);
            return;
        }

        ActiveProfileName = profile.Name;
        ActiveProfileSubtitle = string.IsNullOrWhiteSpace(profile.Author)
            ? "Active voice pack"
            : $"By {profile.Author}";

        var wakeSample = cfg.WakePhrases.FirstOrDefault() ?? "calling";
        _allCommands = profile.AllCommands()
            .Select(cmd => new CommandItemViewModel(
                cmd,
                string.IsNullOrWhiteSpace(cmd.Category) ? "General" : cmd.Category,
                cmd.Name,
                $"\"{wakeSample} {cmd.Phrase}\"",
                cmd.FormatKeys(cfg.StratagemOpenerKey, cfg.StratagemOpenerMode),
                TestCommandAsync))
            .ToList();

        WakeHintText = FormatWakeHint(cfg.WakePhrases);
        ApplyCommandFilter();
    }

    private void ApplyCommandFilter()
    {
        var query = SearchQuery?.Trim() ?? string.Empty;
        FilteredCommands.Clear();

        IEnumerable<CommandItemViewModel> matches = _allCommands;
        if (!string.IsNullOrWhiteSpace(query))
        {
            matches = _allCommands.Where(c =>
                c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || c.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                || c.PhraseHint.Contains(query, StringComparison.OrdinalIgnoreCase)
                || c.Command.Phrase.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var item in matches)
        {
            FilteredCommands.Add(item);
        }

        CommandCountText = FilteredCommands.Count == _allCommands.Count
            ? $"{_allCommands.Count} commands"
            : $"{FilteredCommands.Count} of {_allCommands.Count}";
    }

    private void ApplyStatus(ControllerStatus status)
    {
        IsListening = status == ControllerStatus.Listening;
        IsBusy = status == ControllerStatus.LoadingModel;

        (StatusText, StatusBg, StatusFg, StatusBorder) = status switch
        {
            ControllerStatus.Listening => ("Listening", StatusBrushes.SuccessBg, StatusBrushes.SuccessText, StatusBrushes.SuccessBorder),
            ControllerStatus.LoadingModel => ("Loading...", StatusBrushes.WarningBg, StatusBrushes.WarningText, StatusBrushes.WarningBorder),
            ControllerStatus.Error => ("Error", StatusBrushes.DangerBg, StatusBrushes.DangerText, StatusBrushes.DangerBorder),
            _ => ("Stopped", StatusBrushes.NeutralBg, StatusBrushes.NeutralText, StatusBrushes.NeutralBorder)
        };

        OnPropertyChanged(nameof(ListenButtonText));
    }

    private void RefreshBanner()
    {
        var modelInstalled = _modelManager.IsModelInstalled(_paths.ResolvePath(_controller.Config.ModelDirectory));
        var input = _controller.InputStatus;

        if (_controller.Status == ControllerStatus.Error && !string.IsNullOrWhiteSpace(_controller.LastError))
        {
            SetBanner($"err:{_controller.LastError}", "Engine Error", _controller.LastError, null,
                StatusBrushes.DangerBg, StatusBrushes.DangerText, StatusBrushes.DangerBorder);
            return;
        }

        if (!modelInstalled)
        {
            SetBanner("model-missing", "Voice Model Not Installed",
                "Offline speech recognition requires the TinyASR model. Click Run Wizard to download it.",
                null,
                StatusBrushes.WarningBg, StatusBrushes.WarningText, StatusBrushes.WarningBorder);
            return;
        }

        if (!input.IsReady)
        {
            SetBanner($"input-err:{input.Summary}", "Key Injection Not Ready",
                input.Summary, input.FixInstructions,
                StatusBrushes.DangerBg, StatusBrushes.DangerText, StatusBrushes.DangerBorder);
            return;
        }

        if (input.IsWarningOnly)
        {
            SetBanner($"input-warn:{input.Summary}", "Environment Notice",
                input.Summary, input.FixInstructions,
                StatusBrushes.WarningBg, StatusBrushes.WarningText, StatusBrushes.WarningBorder);
            return;
        }

        _currentBannerKey = null;
        ShowBanner = false;
    }

    private void ShowTransientErrorBanner(string title, string message)
    {
        _dismissedBannerKey = null;
        SetBanner($"transient:{title}:{message}", title, message, null,
            StatusBrushes.DangerBg, StatusBrushes.DangerText, StatusBrushes.DangerBorder);
    }

    private void SetBanner(
        string key,
        string title,
        string message,
        string? fixInstructions,
        IBrush bg,
        IBrush fg,
        IBrush border)
    {
        _currentBannerKey = key;
        if (string.Equals(_dismissedBannerKey, key, StringComparison.Ordinal))
        {
            ShowBanner = false;
            return;
        }

        BannerTitle = title;
        BannerMessage = message;
        BannerFixInstructions = fixInstructions;
        BannerBg = bg;
        BannerFg = fg;
        BannerBorder = border;
        ShowBanner = true;
    }

    private static string FormatWakeHint(IReadOnlyList<string> wakePhrases)
    {
        if (wakePhrases.Count == 0)
        {
            return "No wake phrase configured";
        }

        return $"Wake: {string.Join(" / ", wakePhrases.Select(w => $"\"{w}\""))}";
    }

    private void OnLevelTimerTick(object? sender, EventArgs e)
    {
        var level = _controller.CurrentMicLevel;
        MicLevel = Math.Clamp(Math.Sqrt(Math.Max(0f, level)) * 180.0, 0.0, 100.0);
    }

    private void OnStatusChanged(ControllerStatus status)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || IsWizardActive) return;
            ApplyStatus(status);
            RefreshBanner();
        });
    }

    private void HandlePartialTranscriptChanged(string text)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || IsWizardActive) return;
            PartialTranscript = string.IsNullOrWhiteSpace(text)
                ? (IsListening ? "Listening..." : "Stopped.")
                : text;
        });
    }

    private void OnLogEntryAdded(RecognitionLogEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || IsWizardActive) return;
            _rawLogEntries.Insert(0, entry);
            RecognitionLog.Insert(0, new RecognitionLogItemViewModel(entry));
            while (_rawLogEntries.Count > MaxLogEntries)
            {
                _rawLogEntries.RemoveAt(_rawLogEntries.Count - 1);
            }

            while (RecognitionLog.Count > MaxLogEntries)
            {
                RecognitionLog.RemoveAt(RecognitionLog.Count - 1);
            }

            LogCount = RecognitionLog.Count;
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _levelTimer.Stop();
        _listenCts?.Cancel();
        _listenCts?.Dispose();
        _listenCts = null;

        Wizard?.Dispose();
        Wizard = null;

        _controller.StatusChanged -= OnStatusChanged;
        _controller.PartialTranscriptChanged -= HandlePartialTranscriptChanged;
        _controller.LogEntryAdded -= OnLogEntryAdded;
    }
}
