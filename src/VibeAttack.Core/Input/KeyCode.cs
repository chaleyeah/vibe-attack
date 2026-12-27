using System.Runtime.InteropServices;

namespace VibeAttack.Core.Input;

public enum KeyCode
{
    Up,
    Down,
    Left,
    Right,
    W,
    A,
    S,
    D,
    LeftCtrl,
    RightCtrl,
    LeftShift,
    RightShift,
    LeftAlt,
    RightAlt,
    Tab,
    Space,
    Enter,
    Escape,
    Grave,
    D0,
    D1,
    D2,
    D3,
    D4,
    D5,
    D6,
    D7,
    D8,
    D9,
    F1,
    F2,
    F3,
    F4,
    F5,
    F6,
    F7,
    F8,
    F9,
    F10,
    F11,
    F12
}

public static class KeyCodeParser
{
    public static IReadOnlyList<string> CommonOpenerKeys { get; } =
    [
        "LeftCtrl",
        "RightCtrl",
        "LeftShift",
        "RightShift",
        "LeftAlt",
        "RightAlt",
        "Tab",
        "Grave",
        "Space"
    ];

    private static readonly Dictionary<string, KeyCode> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UP"] = KeyCode.Up,
        ["UPARROW"] = KeyCode.Up,
        ["ARROWUP"] = KeyCode.Up,
        ["DOWN"] = KeyCode.Down,
        ["DOWNARROW"] = KeyCode.Down,
        ["ARROWDOWN"] = KeyCode.Down,
        ["LEFT"] = KeyCode.Left,
        ["LEFTARROW"] = KeyCode.Left,
        ["ARROWLEFT"] = KeyCode.Left,
        ["RIGHT"] = KeyCode.Right,
        ["RIGHTARROW"] = KeyCode.Right,
        ["ARROWRIGHT"] = KeyCode.Right,
        ["W"] = KeyCode.W,
        ["A"] = KeyCode.A,
        ["S"] = KeyCode.S,
        ["D"] = KeyCode.D,
        ["LEFTCTRL"] = KeyCode.LeftCtrl,
        ["LEFTCONTROL"] = KeyCode.LeftCtrl,
        ["LCTRL"] = KeyCode.LeftCtrl,
        ["CTRL"] = KeyCode.LeftCtrl,
        ["RIGHTCTRL"] = KeyCode.RightCtrl,
        ["RIGHTCONTROL"] = KeyCode.RightCtrl,
        ["RCTRL"] = KeyCode.RightCtrl,
        ["LEFTSHIFT"] = KeyCode.LeftShift,
        ["LSHIFT"] = KeyCode.LeftShift,
        ["SHIFT"] = KeyCode.LeftShift,
        ["RIGHTSHIFT"] = KeyCode.RightShift,
        ["RSHIFT"] = KeyCode.RightShift,
        ["LEFTALT"] = KeyCode.LeftAlt,
        ["LALT"] = KeyCode.LeftAlt,
        ["ALT"] = KeyCode.LeftAlt,
        ["RIGHTALT"] = KeyCode.RightAlt,
        ["RALT"] = KeyCode.RightAlt,
        ["TAB"] = KeyCode.Tab,
        ["SPACE"] = KeyCode.Space,
        ["SPACEBAR"] = KeyCode.Space,
        ["ENTER"] = KeyCode.Enter,
        ["RETURN"] = KeyCode.Enter,
        ["ESCAPE"] = KeyCode.Escape,
        ["ESC"] = KeyCode.Escape,
        ["GRAVE"] = KeyCode.Grave,
        ["TILDE"] = KeyCode.Grave,
        ["BACKTICK"] = KeyCode.Grave,
        ["0"] = KeyCode.D0,
        ["1"] = KeyCode.D1,
        ["2"] = KeyCode.D2,
        ["3"] = KeyCode.D3,
        ["4"] = KeyCode.D4,
        ["5"] = KeyCode.D5,
        ["6"] = KeyCode.D6,
        ["7"] = KeyCode.D7,
        ["8"] = KeyCode.D8,
        ["9"] = KeyCode.D9,
        ["D0"] = KeyCode.D0,
        ["D1"] = KeyCode.D1,
        ["D2"] = KeyCode.D2,
        ["D3"] = KeyCode.D3,
        ["D4"] = KeyCode.D4,
        ["D5"] = KeyCode.D5,
        ["D6"] = KeyCode.D6,
        ["D7"] = KeyCode.D7,
        ["D8"] = KeyCode.D8,
        ["D9"] = KeyCode.D9,
        ["F1"] = KeyCode.F1,
        ["F2"] = KeyCode.F2,
        ["F3"] = KeyCode.F3,
        ["F4"] = KeyCode.F4,
        ["F5"] = KeyCode.F5,
        ["F6"] = KeyCode.F6,
        ["F7"] = KeyCode.F7,
        ["F8"] = KeyCode.F8,
        ["F9"] = KeyCode.F9,
        ["F10"] = KeyCode.F10,
        ["F11"] = KeyCode.F11,
        ["F12"] = KeyCode.F12,
    };

    public static bool TryParse(string name, out KeyCode key)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            key = default;
            return false;
        }

        var normalized = name.Trim();
        if (normalized.StartsWith("KEY_", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[4..];
        }

        // Strip underscores/spaces/hyphens so "left_ctrl" and "Left Ctrl" both parse.
        var compact = normalized.Replace("_", string.Empty)
            .Replace("-", string.Empty)
            .Replace(" ", string.Empty);

        return Aliases.TryGetValue(compact, out key) || Enum.TryParse(compact, ignoreCase: true, out key);
    }
}

public sealed record InputEnvironmentStatus(
    bool IsReady,
    bool IsWarningOnly,
    string Summary,
    string? FixInstructions);

public interface IKeyInjector : IDisposable
{
    InputEnvironmentStatus CheckEnvironment();

    void KeyDown(KeyCode key);

    void KeyUp(KeyCode key);
}

public static class KeyInjectorFactory
{
    public static IKeyInjector CreateDefault()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return new WindowsKeyInjector();
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return new LinuxUinputKeyInjector();
        }

        throw new PlatformNotSupportedException($"No key injector implementation is available for {RuntimeInformation.OSDescription}.");
    }
}
