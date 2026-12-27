using Avalonia.Controls;
using VibeAttack.App.ViewModels;

namespace VibeAttack.App.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _boundVm;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += (_, _) =>
        {
            if (_boundVm is not null)
            {
                _boundVm.OpenSettingsRequested -= OnOpenSettingsRequested;
                _boundVm = null;
            }
        };
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.OpenSettingsRequested -= OnOpenSettingsRequested;
        }

        _boundVm = DataContext as MainViewModel;
        if (_boundVm is not null)
        {
            _boundVm.OpenSettingsRequested += OnOpenSettingsRequested;
        }
    }

    private async Task<bool> OnOpenSettingsRequested()
    {
        if (_boundVm is null)
        {
            return false;
        }

        var dialog = new SettingsWindow
        {
            DataContext = _boundVm.CreateSettingsViewModel()
        };

        return await dialog.ShowDialog<bool>(this);
    }
}
