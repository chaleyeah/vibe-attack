using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using VibeAttack.App.ViewModels;
using VibeAttack.App.Views;
using VibeAttack.Core.Audio;
using VibeAttack.Core.Config;
using VibeAttack.Core.Engine;
using VibeAttack.Core.Input;
using VibeAttack.Core.Paths;
using VibeAttack.Core.Profiles;
using VibeAttack.Core.Speech;

namespace VibeAttack.App;

public partial class App : Application
{
    private SoundFlowAudioCapture? _audio;
    private TinyAsrSpeechEngine? _speech;
    private IKeyInjector? _injector;
    private VoiceMacroController? _controller;
    private MainViewModel? _mainViewModel;
    private bool _disposed;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = new PortablePaths();
            paths.EnsureDirectories();

            var configStore = new ConfigStore(paths);
            var profileStore = new ProfileStore(paths);
            var modelManager = new ModelManager();

            _audio = new SoundFlowAudioCapture();
            _speech = new TinyAsrSpeechEngine();
            _injector = KeyInjectorFactory.CreateDefault();
            _controller = new VoiceMacroController(
                paths,
                configStore,
                profileStore,
                modelManager,
                _audio,
                _speech,
                _injector);

            bool showWizard = !configStore.Exists()
                || !_controller.Config.WizardCompleted
                || !modelManager.IsModelInstalled(paths.ResolvePath(_controller.Config.ModelDirectory));

            _mainViewModel = new MainViewModel(paths, profileStore, modelManager, _controller, showWizard);

            var mainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            mainWindow.Closed += (_, _) => DisposeServices();
            desktop.ShutdownRequested += (_, _) => DisposeServices();
            desktop.MainWindow = mainWindow;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void DisposeServices()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try { _mainViewModel?.Dispose(); } catch { }
        try { _controller?.Dispose(); } catch { }
        try { _injector?.Dispose(); } catch { }
        try { _speech?.Dispose(); } catch { }
        try { _audio?.Dispose(); } catch { }
    }
}
