using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using VibeAttack.App.Helpers;
using VibeAttack.Core.Engine;
using VibeAttack.Core.Matching;
using VibeAttack.Core.Profiles;

namespace VibeAttack.App.Models;

public sealed class MicrophoneOption
{
    public const string SystemDefaultLabel = "<System Default>";

    public MicrophoneOption(string displayName, string? deviceName, bool isDefault)
    {
        DisplayName = displayName;
        DeviceName = deviceName;
        IsDefault = isDefault;
    }

    public string DisplayName { get; }
    public string? DeviceName { get; }
    public bool IsDefault { get; }

    public override string ToString() => DisplayName;
}

public sealed class CommandItemViewModel
{
    public CommandItemViewModel(
        MacroCommand command,
        string category,
        string name,
        string phraseHint,
        string keysFormatted,
        Func<CommandItemViewModel, Task> onTest)
    {
        Command = command;
        Category = category;
        Name = name;
        PhraseHint = phraseHint;
        KeysFormatted = keysFormatted;
        TestCommand = new AsyncRelayCommand(() => onTest(this));
    }

    public MacroCommand Command { get; }
    public string Category { get; }
    public string Name { get; }
    public string PhraseHint { get; }
    public string KeysFormatted { get; }
    public IAsyncRelayCommand TestCommand { get; }
}

public sealed class RecognitionLogItemViewModel
{
    public RecognitionLogItemViewModel(RecognitionLogEntry entry)
    {
        TimestampText = $"[{entry.Timestamp:HH:mm:ss}]";
        HeardText = string.IsNullOrWhiteSpace(entry.HeardText) ? "(silence)" : entry.HeardText;
        MatchedCommandName = entry.MatchedCommandName;
        ScoreText = entry.Score > 0 ? $"{entry.Score * 100:0}%" : string.Empty;
        LatencyText = entry.LatencyMs > 0 ? $"{entry.LatencyMs} ms" : string.Empty;
        KeysSummary = entry.KeysSummary;

        (OutcomeLabel, OutcomeBg, OutcomeFg, OutcomeBorder) = entry.Status switch
        {
            MatchStatus.Matched => ("Matched", StatusBrushes.SuccessBg, StatusBrushes.SuccessText, StatusBrushes.SuccessBorder),
            MatchStatus.NoWakePhrase => ("No Wake", StatusBrushes.WarningBg, StatusBrushes.WarningText, StatusBrushes.WarningBorder),
            MatchStatus.BelowThreshold => ("Low Conf", StatusBrushes.DangerBg, StatusBrushes.DangerText, StatusBrushes.DangerBorder),
            _ => ("Empty", StatusBrushes.NeutralBg, StatusBrushes.NeutralText, StatusBrushes.NeutralBorder)
        };

        HasMatchDetails = !string.IsNullOrWhiteSpace(MatchedCommandName) || !string.IsNullOrWhiteSpace(ScoreText) || !string.IsNullOrWhiteSpace(LatencyText);
        HasKeysSummary = !string.IsNullOrWhiteSpace(KeysSummary);
    }

    public string TimestampText { get; }
    public string HeardText { get; }
    public string OutcomeLabel { get; }
    public IBrush OutcomeBg { get; }
    public IBrush OutcomeFg { get; }
    public IBrush OutcomeBorder { get; }
    public string? MatchedCommandName { get; }
    public string ScoreText { get; }
    public string LatencyText { get; }
    public string? KeysSummary { get; }
    public bool HasMatchDetails { get; }
    public bool HasKeysSummary { get; }
}
