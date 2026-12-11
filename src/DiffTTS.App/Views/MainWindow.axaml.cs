using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
    /// DIFFTTS_SNAPSHOT_EXPORT=&lt;wav&gt; first renders every line and exports the mix.
    /// </summary>
    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT") is not { Length: > 0 } path)
        {
            return;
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
            ArrangePanels(model.Settings);
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Settings))
        {
            ArrangePanels(Model.Settings);
        }
    }

    /// <summary>Puts the portrait and the parameter panel on the chosen sides of the lines; the portrait sits outside when both share a side.</summary>
    private void ArrangePanels(AppSettings settings)
    {
        var left = new List<Control>();
        var right = new List<Control>();
        if (settings.PortraitSide == PanelSide.Left)
        {
            left.Add(PortraitPanel);
        }
        (settings.ParametersSide == PanelSide.Left ? left : right).Add(ParamsPanel);
        if (settings.PortraitSide == PanelSide.Right)
        {
            right.Add(PortraitPanel);
        }
        PortraitPanel.IsVisible = settings.PortraitSide != PanelSide.Hidden;
        // A hidden panel must still point at an existing column, or Grid measuring fails.
        Grid.SetColumn(PortraitPanel, 0);
        var order = left.Append(LinesPanel).Concat(right).ToList();
        Body.ColumnDefinitions.Clear();
        foreach (var (panel, column) in order.Select((p, i) => (p, i)))
        {
            Body.ColumnDefinitions.Add(new ColumnDefinition(panel == LinesPanel ? GridLength.Star : GridLength.Auto));
            Grid.SetColumn(panel, column);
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
