using Avalonia.Controls;
using Avalonia.Interactivity;
using DiffTTS.App.ViewModels;

namespace DiffTTS.App.Views;

public sealed partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void OnRefreshComponents(object? sender, RoutedEventArgs e) => (DataContext as SettingsViewModel)?.Components.Refresh();
}
