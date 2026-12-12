using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DiffTTS.App.Services;
using DiffTTS.App.ViewModels;
using DiffTTS.App.Views;

namespace DiffTTS.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Strings.Apply(this, AppSettings.Load().Language);
            var model = new MainViewModel();
            desktop.MainWindow = new MainWindow { DataContext = model };
            desktop.ShutdownRequested += (_, _) => model.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
