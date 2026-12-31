using VibeAttack.Core.Config;
using VibeAttack.Core.Engine;
using VibeAttack.Core.Input;
using VibeAttack.Core.Matching;
using VibeAttack.Core.Paths;
using VibeAttack.Core.Profiles;
using Xunit;

namespace VibeAttack.Core.Tests;

public class ConfigAndProfileTests : IDisposable
{
    private readonly string _tempDir;

    public ConfigAndProfileTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"vibe-attack-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    internal static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "profiles", "hd2.yaml")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException($"Could not locate profiles/hd2.yaml walking up from {AppContext.BaseDirectory}");
    }

    [Fact]
    public void PortablePaths_ResolvesRelativeAndAbsolutePaths_AndCreatesDirectories()
    {
        var paths = new PortablePaths(_tempDir);
        Assert.Equal(Path.GetFullPath(_tempDir), Path.GetFullPath(paths.BaseDirectory));
        Assert.StartsWith(Path.GetFullPath(_tempDir), Path.GetFullPath(paths.ConfigFilePath));
        Assert.StartsWith(Path.GetFullPath(_tempDir), Path.GetFullPath(paths.ProfilesDirectory));
        Assert.StartsWith(Path.GetFullPath(_tempDir), Path.GetFullPath(paths.ModelsDirectory));
        Assert.StartsWith(Path.GetFullPath(paths.ModelsDirectory), Path.GetFullPath(paths.DefaultModelDirectory));

        var rel = paths.ResolvePath("models/custom");
        Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "models", "custom")), Path.GetFullPath(rel));

        var abs = Path.GetFullPath(Path.Combine(_tempDir, "elsewhere"));
        Assert.Equal(abs, Path.GetFullPath(paths.ResolvePath(abs)));

        paths.EnsureDirectories();
        Assert.True(Directory.Exists(paths.ProfilesDirectory));
        Assert.True(Directory.Exists(paths.ModelsDirectory));
    }

    [Fact]
    public void ConfigStore_RoundTrip_AtomicSaveAndDefaults()
    {
        var paths = new PortablePaths(_tempDir);
        var store = new ConfigStore(paths);

        Assert.False(store.Exists());
        var defaults = store.Load();
        Assert.Equal("hd2", defaults.ActiveProfile);
        Assert.Equal("LeftCtrl", defaults.StratagemOpenerKey);
        Assert.Equal(OpenerMode.Tap, defaults.StratagemOpenerMode);
        Assert.False(defaults.WizardCompleted);
        Assert.Contains("calling", defaults.WakePhrases);
        Assert.Contains("requesting", defaults.WakePhrases);

        var updated = defaults.Clone();
        updated.AudioDeviceName = "USB Headset Mic";
        updated.WakePhrases = ["deploying", "calling"];
        updated.MatchThreshold = 0.85;
        updated.StratagemOpenerKey = "LeftShift";
        updated.StratagemOpenerMode = OpenerMode.Hold;
        updated.OpenerDelayMs = 90;
        updated.KeyDwellMs = 55;
        updated.KeyGapMs = 45;
        updated.WizardCompleted = true;

        store.Save(updated);
        Assert.True(store.Exists());

        // No leftover temp files in base directory
        var leftoverTemps = Directory.GetFiles(_tempDir, "*.tmp");
        Assert.Empty(leftoverTemps);

        var reloaded = store.Load();
        Assert.Equal("USB Headset Mic", reloaded.AudioDeviceName);
        Assert.Equal(["deploying", "calling"], reloaded.WakePhrases);
        Assert.Equal(0.85, reloaded.MatchThreshold, 3);
        Assert.Equal("LeftShift", reloaded.StratagemOpenerKey);
        Assert.Equal(OpenerMode.Hold, reloaded.StratagemOpenerMode);
        Assert.Equal(90, reloaded.OpenerDelayMs);
        Assert.Equal(55, reloaded.KeyDwellMs);
        Assert.Equal(45, reloaded.KeyGapMs);
        Assert.True(reloaded.WizardCompleted);
    }

    [Fact]
    public void ConfigStore_ClampsOutOfRangeValues()
    {
        var paths = new PortablePaths(_tempDir);
        var store = new ConfigStore(paths);
        var cfg = new AppConfig
        {
            MatchThreshold = 1.5,
            OpenerDelayMs = 1,
            KeyDwellMs = 999,
            KeyGapMs = 0,
        };
        store.Save(cfg);
        var loaded = store.Load();

        Assert.InRange(loaded.MatchThreshold, 0.40, 0.98);
        Assert.InRange(loaded.OpenerDelayMs, 10, 500);
        Assert.InRange(loaded.KeyDwellMs, 15, 250);
        Assert.InRange(loaded.KeyGapMs, 15, 250);
    }

    [Fact]
    public void ConfigStore_MigratesLegacySherpaModelDirectory()
    {
        var paths = new PortablePaths(_tempDir);
        var store = new ConfigStore(paths);
        File.WriteAllText(
            paths.ConfigFilePath,
            $"model_directory: models/{VibeAttack.Core.Speech.ModelManager.LegacySherpaModelName}\n");

        var loaded = store.Load();
        Assert.Equal($"models/{VibeAttack.Core.Speech.ModelManager.DefaultModelName}", loaded.ModelDirectory);
    }

    [Fact]
    public void RecognitionLogStore_AppendAndSaveSnapshot_PersistChronologically()
    {
        var paths = new PortablePaths(_tempDir);
        var logStore = new RecognitionLogStore(paths);
        var t1 = new DateTime(2026, 12, 31, 15, 30, 10);
        var t2 = new DateTime(2026, 12, 31, 15, 31, 20);

        var e1 = new RecognitionLogEntry(t1, "Calling reinforcements.", MatchStatus.Matched, "Reinforce", 1.0, 210, "Tap LeftCtrl → ↑ ↓ → ← ↑");
        var e2 = new RecognitionLogEntry(t2, "Calling unknown stuff.", MatchStatus.BelowThreshold, "Resupply", 0.52, 195, null);

        logStore.Append(e1);
        logStore.Append(e2);

        var dailyPath = logStore.GetDailyLogPath(t1);
        Assert.True(File.Exists(dailyPath));
        var dailyLines = File.ReadAllLines(dailyPath);
        Assert.Equal(2, dailyLines.Length);
        Assert.Contains("[Matched] 100% 210ms", dailyLines[0]);
        Assert.Contains("Command: Reinforce", dailyLines[0]);
        Assert.Contains("Closest: Resupply", dailyLines[1]);

        // SaveSnapshot orders chronologically even when passed newest-first (UI order).
        var snapshotPath = logStore.SaveSnapshot([e2, e1], t2);
        Assert.True(File.Exists(snapshotPath));
        var snapLines = File.ReadAllLines(snapshotPath);
        Assert.Equal(2, snapLines.Length);
        Assert.Contains("15:30:10", snapLines[0]);
        Assert.Contains("15:31:20", snapLines[1]);
    }

    [Fact]
    public void ProfileStore_Hd2Profile_All125MacrosValid()
    {
        var repoRoot = FindRepoRoot();
        var paths = new PortablePaths(repoRoot);
        var store = new ProfileStore(paths);

        var profiles = store.ListProfiles();
        Assert.Contains("hd2", profiles);

        var profile = store.Load("hd2");
        Assert.False(string.IsNullOrWhiteSpace(profile.Name));
        Assert.Equal(10, profile.Categories.Count);

        var commands = profile.AllCommands();
        Assert.Equal(125, commands.Count);

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cmd in commands)
        {
            Assert.False(string.IsNullOrWhiteSpace(cmd.Name), "Command name must not be empty");
            Assert.True(seenNames.Add(cmd.Name), $"Duplicate command name: {cmd.Name}");
            Assert.False(string.IsNullOrWhiteSpace(cmd.Phrase), $"Empty phrase on {cmd.Name}");
            Assert.False(string.IsNullOrWhiteSpace(cmd.Category), $"Empty category on {cmd.Name}");
            Assert.NotEmpty(cmd.Keys);

            foreach (var keyName in cmd.Keys)
            {
                Assert.True(
                    KeyCodeParser.TryParse(keyName, out _),
                    $"Unrecognized key '{keyName}' in command '{cmd.Name}'");
            }

            var formatted = cmd.FormatKeys("LeftCtrl", OpenerMode.Tap);
            Assert.False(string.IsNullOrWhiteSpace(formatted));
        }

        // Spot-check verified wiki sequences (including previously wrong/missing stratagems).
        var byName = commands.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["Right", "Right", "Down", "Left", "Right", "Up"], byName["Orbital Napalm Barrage"].Keys);
        Assert.Equal(["Right", "Down", "Up", "Up", "Left", "Down", "Down"], byName["Orbital 380mm HE Barrage"].Keys);
        Assert.Equal(["Left", "Down", "Right", "Down", "Left", "Down", "Up", "Left", "Right"], byName["TD-110 Maelstrom"].Keys);
        Assert.Equal(["Up", "Down", "Down", "Up", "Up", "Down", "Down", "Up", "Up"], byName["Eagle Fly By"].Keys);
        Assert.Equal(["Down", "Up", "Right", "Right", "Up"], byName["A/MG-43 Machine Gun Sentry"].Keys);
        Assert.Equal(["Down", "Right", "Up", "Up", "Up"], byName["B-100 Portable Hellbomb"].Keys);
    }

    [Theory]
    [InlineData("Up", KeyCode.Up)]
    [InlineData("Down", KeyCode.Down)]
    [InlineData("Left", KeyCode.Left)]
    [InlineData("Right", KeyCode.Right)]
    [InlineData("LeftCtrl", KeyCode.LeftCtrl)]
    [InlineData("KEY_UP", KeyCode.Up)]
    [InlineData("KEY_DOWN", KeyCode.Down)]
    [InlineData("KEY_LEFT", KeyCode.Left)]
    [InlineData("KEY_RIGHT", KeyCode.Right)]
    [InlineData("KEY_LEFTCTRL", KeyCode.LeftCtrl)]
    [InlineData("KEY_RIGHTCTRL", KeyCode.RightCtrl)]
    [InlineData("KEY_LEFTSHIFT", KeyCode.LeftShift)]
    [InlineData("KEY_LEFTALT", KeyCode.LeftAlt)]
    public void KeyCodeParser_ParsesPortableAndLegacyNames(string input, KeyCode expected)
    {
        Assert.True(KeyCodeParser.TryParse(input, out var actual), $"Failed to parse '{input}'");
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("NOT_A_REAL_KEY")]
    public void KeyCodeParser_RejectsInvalidNames(string input)
    {
        Assert.False(KeyCodeParser.TryParse(input, out _));
    }
}
