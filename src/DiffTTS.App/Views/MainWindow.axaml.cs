using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DiffTTS.App.Services;
using DiffTTS.App.ViewModels;
using DiffTTS.Core.Editing;

namespace DiffTTS.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private MainViewModel Model => (MainViewModel)DataContext!;

    /// <summary>
    /// Dev check: DIFFTTS_SNAPSHOT=&lt;png&gt; saves an image of this window a few seconds after start and quits.
    /// DIFFTTS_SNAPSHOT_THEME=light|dark and DIFFTTS_SNAPSHOT_SELECT=&lt;line index&gt; set the theme and the selected line first.
    /// DIFFTTS_SNAPSHOT_EXPORT=&lt;wav&gt; renders every line and exports the mix.
    /// </summary>
    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT") is not { Length: > 0 } path)
        {
            return;
        }
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_THEME") is { Length: > 0 } theme)
        {
            Model.Settings = Model.Settings with { Theme = theme == "light" ? AppTheme.Light : AppTheme.Dark };
        }
        if (int.TryParse(Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_SELECT"), out var select) && select >= 0 && select < Model.Lines.Count)
        {
            Model.SelectedLine = Model.Lines[select];
        }
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_EXPORT") is { Length: > 0 } wav)
        {
            await Model.Export(wav);
            Model.SelectedLine = Model.Lines.LastOrDefault();
        }
        await Task.Delay(TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_DELAY"), System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 3));
        var size = new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height);
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
        bitmap.Render(this);
        bitmap.Save(path, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Close();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainViewModel model)
        {
            model.PropertyChanged += OnModelChanged;
            Apply(model.Settings);
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Settings))
        {
            Apply(Model.Settings);
        }
    }

    private void Apply(AppSettings settings)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = settings.Theme == AppTheme.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
        ArrangePanels(settings);
    }

    /// <summary>Puts the voice rail and the inspector on the chosen sides of the script.</summary>
    private void ArrangePanels(AppSettings settings)
    {
        var left = new List<Control>();
        var right = new List<Control>();
        (settings.RailSide == PanelSide.Left ? left : right).Add(RailPanel);
        (settings.InspectorSide == PanelSide.Left ? left : right).Add(InspectorPanel);
        var order = left.Append(ScriptPanel).Concat(right).ToList();
        Body.ColumnDefinitions.Clear();
        foreach (var (panel, column) in order.Select((p, i) => (p, i)))
        {
            Body.ColumnDefinitions.Add(new ColumnDefinition(panel == ScriptPanel ? GridLength.Star : GridLength.Auto));
            Grid.SetColumn(panel, column);
        }
        // The border that separates a panel from the script faces the script.
        RailPanel.BorderThickness = settings.RailSide == PanelSide.Left ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0);
        InspectorPanel.BorderThickness = settings.InspectorSide == PanelSide.Left ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0);
    }

    private void OnVoicePicked(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is VoiceItem voice && Model.SelectedLine is { } line && line.Voice != voice)
        {
            line.Voice = voice;
        }
    }

    /// <summary>Enter adds a line after this one and moves the cursor there; Shift+Enter is left to the text box.</summary>
    private void OnLineKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift) || sender is not TextBox { DataContext: LineViewModel line })
        {
            return;
        }
        e.Handled = true;
        Model.SelectedLine = line;
        Model.AddLineCommand.Execute(null);
        var added = Model.SelectedLine;
        Dispatcher.UIThread.Post(() =>
        {
            if (added is not null && LinesList.ContainerFromItem(added) is { } container)
            {
                container.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnLineFocused(object? sender, FocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: LineViewModel line })
        {
            Model.SelectedLine = line;
        }
    }

    private async void OnAddVoice(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Strings.Get("Dialog.PickSinger") });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            Model.AddVoice(path);
        }
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType(Strings.Get("Dialog.Script")) { Patterns = ["*" + DttsScript.Extension] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            Model.TryOpen(path);
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        var path = Model.ScriptPath;
        if (path is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                DefaultExtension = DttsScript.Extension,
                SuggestedFileName = "script" + DttsScript.Extension,
                FileTypeChoices = [new FilePickerFileType(Strings.Get("Dialog.Script")) { Patterns = ["*" + DttsScript.Extension] }],
            });
            path = file?.TryGetLocalPath();
        }
        if (path is not null)
        {
            Model.Save(path);
        }
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            DefaultExtension = ".wav",
            SuggestedFileName = Path.GetFileNameWithoutExtension(Model.ScriptPath ?? "difftts") + ".wav",
            FileTypeChoices = [new FilePickerFileType(Strings.Get("Dialog.Wav")) { Patterns = ["*.wav"] }],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            await Model.Export(path);
        }
    }

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow { DataContext = new SettingsViewModel(Model.Settings) };
        if (await dialog.ShowDialog<bool>(this) && dialog.DataContext is SettingsViewModel edited)
        {
            Model.UpdateSettings(edited.ToSettings());
        }
    }
}
