using VibeAttack.Core.Config;
using VibeAttack.Core.Input;
using YamlDotNet.Serialization;

namespace VibeAttack.Core.Profiles;

public sealed class MacroCommand
{
    public string Name { get; set; } = string.Empty;

    public string Phrase { get; set; } = string.Empty;

    public List<string> Keys { get; set; } = [];

    [YamlIgnore]
    public string Category { get; set; } = string.Empty;

    public string FormatKeys(string? openerKey = null, OpenerMode openerMode = OpenerMode.None)
    {
        var keyTokens = Keys.Select(FormatSingleKey).ToArray();
        var sequence = string.Join(' ', keyTokens);

        if (openerMode == OpenerMode.None || string.IsNullOrWhiteSpace(openerKey))
        {
            return sequence;
        }

        var openerDisplay = FormatOpenerKey(openerKey);
        return openerMode switch
        {
            OpenerMode.Tap => string.IsNullOrEmpty(sequence)
                ? $"Tap {openerDisplay}"
                : $"Tap {openerDisplay} → {sequence}",
            OpenerMode.Hold => string.IsNullOrEmpty(sequence)
                ? $"Hold {openerDisplay}"
                : $"Hold {openerDisplay} + {sequence}",
            _ => sequence
        };
    }

    private static string FormatSingleKey(string rawKey)
    {
        if (KeyCodeParser.TryParse(rawKey, out var key))
        {
            return key switch
            {
                KeyCode.Up => "↑",
                KeyCode.Down => "↓",
                KeyCode.Left => "←",
                KeyCode.Right => "→",
                KeyCode.LeftCtrl => "LCtrl",
                KeyCode.RightCtrl => "RCtrl",
                KeyCode.LeftShift => "LShift",
                KeyCode.RightShift => "RShift",
                KeyCode.LeftAlt => "LAlt",
                KeyCode.RightAlt => "RAlt",
                KeyCode.D0 => "0",
                KeyCode.D1 => "1",
                KeyCode.D2 => "2",
                KeyCode.D3 => "3",
                KeyCode.D4 => "4",
                KeyCode.D5 => "5",
                KeyCode.D6 => "6",
                KeyCode.D7 => "7",
                KeyCode.D8 => "8",
                KeyCode.D9 => "9",
                _ => key.ToString()
            };
        }

        return rawKey;
    }

    private static string FormatOpenerKey(string rawKey)
    {
        if (KeyCodeParser.TryParse(rawKey, out var key))
        {
            return key switch
            {
                KeyCode.LeftCtrl => "LeftCtrl",
                KeyCode.RightCtrl => "RightCtrl",
                KeyCode.LeftShift => "LeftShift",
                KeyCode.RightShift => "RightShift",
                KeyCode.LeftAlt => "LeftAlt",
                KeyCode.RightAlt => "RightAlt",
                _ => key.ToString()
            };
        }

        return rawKey;
    }
}

public sealed class MacroCategory
{
    public string Name { get; set; } = string.Empty;

    public List<MacroCommand> Macros { get; set; } = [];
}

public sealed class MacroProfile
{
    public string Name { get; set; } = string.Empty;

    public string? Author { get; set; }

    public List<MacroCategory> Categories { get; set; } = [];

    public IReadOnlyList<MacroCommand> AllCommands()
    {
        var result = new List<MacroCommand>();
        foreach (var category in Categories)
        {
            if (category?.Macros is null)
            {
                continue;
            }

            foreach (var macro in category.Macros)
            {
                if (macro is null)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(macro.Category))
                {
                    macro.Category = category.Name;
                }

                result.Add(macro);
            }
        }

        return result;
    }
}
