using Avalonia.Media;

namespace VibeAttack.App.Helpers;

public static class StatusBrushes
{
    public static IBrush SuccessText { get; } = SolidColorBrush.Parse("#4ADE80").ToImmutable();
    public static IBrush SuccessBg { get; } = SolidColorBrush.Parse("#132F20").ToImmutable();
    public static IBrush SuccessBorder { get; } = SolidColorBrush.Parse("#1F5939").ToImmutable();

    public static IBrush WarningText { get; } = SolidColorBrush.Parse("#FBBF24").ToImmutable();
    public static IBrush WarningBg { get; } = SolidColorBrush.Parse("#362812").ToImmutable();
    public static IBrush WarningBorder { get; } = SolidColorBrush.Parse("#664A18").ToImmutable();

    public static IBrush DangerText { get; } = SolidColorBrush.Parse("#F87171").ToImmutable();
    public static IBrush DangerBg { get; } = SolidColorBrush.Parse("#38191B").ToImmutable();
    public static IBrush DangerBorder { get; } = SolidColorBrush.Parse("#6B292D").ToImmutable();

    public static IBrush NeutralText { get; } = SolidColorBrush.Parse("#A8B1C4").ToImmutable();
    public static IBrush NeutralBg { get; } = SolidColorBrush.Parse("#232836").ToImmutable();
    public static IBrush NeutralBorder { get; } = SolidColorBrush.Parse("#394156").ToImmutable();

    public static IBrush InfoText { get; } = SolidColorBrush.Parse("#93C5FD").ToImmutable();
    public static IBrush InfoBg { get; } = SolidColorBrush.Parse("#18253A").ToImmutable();
    public static IBrush InfoBorder { get; } = SolidColorBrush.Parse("#2A4369").ToImmutable();
}
