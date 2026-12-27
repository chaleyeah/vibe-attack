using VibeAttack.Core.Speech;

namespace VibeAttack.Core.Config;

public enum OpenerMode
{
    Tap,
    Hold,
    None
}

public sealed class AppConfig
{
    private double _matchThreshold = 0.78;
    private int _openerDelayMs = 60;
    private int _keyDwellMs = 40;
    private int _keyGapMs = 40;

    public string? AudioDeviceName { get; set; }

    public string ModelDirectory { get; set; } = $"models/{ModelManager.DefaultModelName}";

    public string ActiveProfile { get; set; } = "hd2";

    public List<string> WakePhrases { get; set; } = ["calling", "requesting"];

    public double MatchThreshold
    {
        get => _matchThreshold;
        set => _matchThreshold = double.IsNaN(value) ? 0.78 : Math.Clamp(value, 0.40, 0.98);
    }

    public string StratagemOpenerKey { get; set; } = "LeftCtrl";

    public OpenerMode StratagemOpenerMode { get; set; } = OpenerMode.Tap;

    public int OpenerDelayMs
    {
        get => _openerDelayMs;
        set => _openerDelayMs = Math.Clamp(value, 10, 500);
    }

    public int KeyDwellMs
    {
        get => _keyDwellMs;
        set => _keyDwellMs = Math.Clamp(value, 15, 250);
    }

    public int KeyGapMs
    {
        get => _keyGapMs;
        set => _keyGapMs = Math.Clamp(value, 15, 250);
    }

    public bool WizardCompleted { get; set; }

    public AppConfig Clone()
    {
        return new AppConfig
        {
            AudioDeviceName = AudioDeviceName,
            ModelDirectory = ModelDirectory,
            ActiveProfile = ActiveProfile,
            WakePhrases = WakePhrases is null ? [] : [.. WakePhrases],
            MatchThreshold = MatchThreshold,
            StratagemOpenerKey = StratagemOpenerKey,
            StratagemOpenerMode = StratagemOpenerMode,
            OpenerDelayMs = OpenerDelayMs,
            KeyDwellMs = KeyDwellMs,
            KeyGapMs = KeyGapMs,
            WizardCompleted = WizardCompleted
        };
    }
}
