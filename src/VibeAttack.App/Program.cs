using Avalonia;
using VibeAttack.Core.Audio;
using VibeAttack.Core.Config;
using VibeAttack.Core.Engine;
using VibeAttack.Core.Input;
using VibeAttack.Core.Paths;
using VibeAttack.Core.Profiles;
using VibeAttack.Core.Speech;

namespace VibeAttack.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase)))
        {
            return RunSelfCheckMode();
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    private static int RunSelfCheckMode()
    {
        try
        {
            var paths = new PortablePaths();
            var configStore = new ConfigStore(paths);
            var profileStore = new ProfileStore(paths);
            var modelManager = new ModelManager();
            using var audio = new SoundFlowAudioCapture();
            using var speech = new TinyAsrSpeechEngine();
            using var injector = KeyInjectorFactory.CreateDefault();
            using var controller = new VoiceMacroController(
                paths,
                configStore,
                profileStore,
                modelManager,
                audio,
                speech,
                injector);

            var report = controller.RunSelfCheck();
            Console.WriteLine(report);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Self-check failed: {ex.Message}");
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
