using Avalonia.Controls;
using Avalonia.Interactivity;
using DiffTTS.App.ViewModels;

namespace DiffTTS.App.Views;

public sealed partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SettingsViewModel settings)
            {
                settings.Components.PropertyChanged += OnComponentsChanged;
            }
        };
    }

    /// <summary>The progress window opens when an installation starts and stays to show its result.</summary>
    private async void OnComponentsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ComponentsViewModel.IsBusy) && sender is ComponentsViewModel { IsBusy: true } components)
        {
            await new InstallWindow { DataContext = components }.ShowDialog(this);
        }
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnRefreshComponents(object? sender, RoutedEventArgs e) => (DataContext as SettingsViewModel)?.Components.Refresh();
}
