using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VibeAttack.Core.Config;
using VibeAttack.Core.Engine;
using VibeAttack.Core.Input;
using VibeAttack.Core.Profiles;

namespace VibeAttack.App.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly VoiceMacroController _controller;

    public event Action<bool>? CloseRequested;

    public SettingsViewModel(ProfileStore profileStore, VoiceMacroController controller)
    {
        _controller = controller;
        var cfg = controller.Config;

        _wakePhrasesText = string.Join(", ", cfg.WakePhrases);
        _matchThreshold = Math.Clamp(cfg.MatchThreshold, 0.40, 0.98);
        _selectedOpenerKey = string.IsNullOrWhiteSpace(cfg.StratagemOpenerKey) ? "LeftCtrl" : cfg.StratagemOpenerKey;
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

        var profiles = profileStore.ListProfiles();
        AvailableProfiles = new ObservableCollection<string>(profiles.Count > 0 ? profiles : new[] { cfg.ActiveProfile });
        _selectedProfile = AvailableProfiles.FirstOrDefault(p => string.Equals(p, cfg.ActiveProfile, StringComparison.OrdinalIgnoreCase))
                           ?? AvailableProfiles.FirstOrDefault()
                           ?? "hd2";
    }

    public ObservableCollection<string> OpenerKeys { get; }
    public ObservableCollection<OpenerMode> OpenerModes { get; }
    public ObservableCollection<string> AvailableProfiles { get; }

    [ObservableProperty]
    private string _wakePhrasesText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MatchThresholdPercentText))]
    private double _matchThreshold;

    public string MatchThresholdPercentText => $"{MatchThreshold * 100:0}%";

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
    private string _selectedProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    [RelayCommand]
    private void Save()
    {
        try
        {
            ErrorMessage = null;
            var updated = _controller.Config.Clone();

            var parsedWake = WakePhrasesText
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (parsedWake.Count == 0)
            {
                ErrorMessage = "Enter at least one wake phrase (for example: calling, requesting).";
                return;
            }

            updated.WakePhrases = parsedWake;
            updated.MatchThreshold = Math.Clamp(MatchThreshold, 0.40, 0.98);
            updated.StratagemOpenerKey = string.IsNullOrWhiteSpace(SelectedOpenerKey) ? "LeftCtrl" : SelectedOpenerKey;
            updated.StratagemOpenerMode = SelectedOpenerMode;
            updated.OpenerDelayMs = Math.Clamp((int)(OpenerDelayMs ?? 60), 10, 500);
            updated.KeyDwellMs = Math.Clamp((int)(KeyDwellMs ?? 40), 15, 250);
            updated.KeyGapMs = Math.Clamp((int)(KeyGapMs ?? 40), 15, 250);
            updated.ActiveProfile = string.IsNullOrWhiteSpace(SelectedProfile) ? updated.ActiveProfile : SelectedProfile;

            _controller.UpdateConfig(updated, save: true);
            CloseRequested?.Invoke(true);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseRequested?.Invoke(false);
    }
}
