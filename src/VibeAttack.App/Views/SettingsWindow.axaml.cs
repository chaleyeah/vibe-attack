using Avalonia.Controls;
using VibeAttack.App.ViewModels;

namespace VibeAttack.App.Views;

public partial class SettingsWindow : Window
{
    private SettingsViewModel? _boundVm;

    public SettingsWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += (_, _) =>
        {
            if (_boundVm is not null)
            {
                _boundVm.CloseRequested -= OnCloseRequested;
                _boundVm = null;
            }
        };
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.CloseRequested -= OnCloseRequested;
        }

        _boundVm = DataContext as SettingsViewModel;
        if (_boundVm is not null)
        {
            _boundVm.CloseRequested += OnCloseRequested;
        }
    }

    private void OnCloseRequested(bool saved)
    {
        Close(saved);
    }
}
