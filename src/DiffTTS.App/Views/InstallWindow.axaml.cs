using Avalonia.Controls;
using Avalonia.Interactivity;
using DiffTTS.App.ViewModels;

namespace DiffTTS.App.Views;

/// <summary>Shows what the installation is doing; closing it while it runs cancels the installation.</summary>
public sealed partial class InstallWindow : Window
{
    public InstallWindow()
    {
        InitializeComponent();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is ComponentsViewModel { IsFinished: false } model)
        {
            model.CancelInstallCommand.Execute(null);
        }
        base.OnClosing(e);
    }
}
