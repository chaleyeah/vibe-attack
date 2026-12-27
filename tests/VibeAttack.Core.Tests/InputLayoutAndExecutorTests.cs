using System.Runtime.InteropServices;
using VibeAttack.Core.Config;
using VibeAttack.Core.Input;
using Xunit;

namespace VibeAttack.Core.Tests;

public class InputLayoutAndExecutorTests
{
    private sealed class RecordingKeyInjector : IKeyInjector
    {
        public List<(string Action, KeyCode Key)> Events { get; } = [];
        private readonly object _lock = new();

        public InputEnvironmentStatus CheckEnvironment() =>
            new(true, false, "Mock injector ready", null);

        public void KeyDown(KeyCode key)
        {
            lock (_lock) Events.Add(("Down", key));
        }

        public void KeyUp(KeyCode key)
        {
            lock (_lock) Events.Add(("Up", key));
        }

        public void Dispose() { }
    }

    [Fact]
    public void InteropStructSizes_Match64BitAbi()
    {
        Assert.Equal(40, Marshal.SizeOf<WindowsKeyInjector.INPUT>());
        Assert.Equal(24, Marshal.SizeOf<LinuxUinputKeyInjector.InputEvent>());
        Assert.Equal(92, Marshal.SizeOf<LinuxUinputKeyInjector.UinputSetup>());
    }

    [Fact]
    public async Task MacroExecutor_TapMode_OrdersOpenerThenSequence()
    {
        using var mock = new RecordingKeyInjector();
        using var executor = new MacroExecutor(mock);

        await executor.ExecuteNowAsync(
            [KeyCode.Down, KeyCode.Up, KeyCode.Right],
            KeyCode.LeftCtrl,
            OpenerMode.Tap,
            openerDelayMs: 10,
            dwellMs: 15,
            gapMs: 15);

        Assert.Equal(
            [
                ("Down", KeyCode.LeftCtrl),
                ("Up", KeyCode.LeftCtrl),
                ("Down", KeyCode.Down),
                ("Up", KeyCode.Down),
                ("Down", KeyCode.Up),
                ("Up", KeyCode.Up),
                ("Down", KeyCode.Right),
                ("Up", KeyCode.Right),
            ],
            mock.Events);
    }

    [Fact]
    public async Task MacroExecutor_HoldMode_HoldsOpenerAcrossSequence()
    {
        using var mock = new RecordingKeyInjector();
        using var executor = new MacroExecutor(mock);

        await executor.ExecuteNowAsync(
            [KeyCode.Down, KeyCode.Left],
            KeyCode.LeftCtrl,
            OpenerMode.Hold,
            openerDelayMs: 10,
            dwellMs: 15,
            gapMs: 15);

        Assert.Equal(
            [
                ("Down", KeyCode.LeftCtrl),
                ("Down", KeyCode.Down),
                ("Up", KeyCode.Down),
                ("Down", KeyCode.Left),
                ("Up", KeyCode.Left),
                ("Up", KeyCode.LeftCtrl),
            ],
            mock.Events);
    }

    [Fact]
    public async Task MacroExecutor_NoneMode_SendsOnlySequenceKeys()
    {
        using var mock = new RecordingKeyInjector();
        using var executor = new MacroExecutor(mock);

        await executor.ExecuteNowAsync(
            [KeyCode.Up, KeyCode.Down],
            KeyCode.LeftCtrl,
            OpenerMode.None,
            openerDelayMs: 10,
            dwellMs: 15,
            gapMs: 15);

        Assert.Equal(
            [
                ("Down", KeyCode.Up),
                ("Up", KeyCode.Up),
                ("Down", KeyCode.Down),
                ("Up", KeyCode.Down),
            ],
            mock.Events);
    }
}
