using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DiffTTS.App.Services;
using DiffTTS.App.ViewModels;
using DiffTTS.Core.Editing;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;

namespace DiffTTS.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        LinesList.PointerMoved += OnListPointerMoved;
        LinesList.PointerReleased += OnListPointerReleased;
        AddHandler(KeyDownEvent, OnWindowKeyDown);
    }

    /// <summary>Enter outside any input adds a line (also in an empty script); Space toggles play and pause.</summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.S or Key.O or Key.N)
        {
            e.Handled = true;
            if (e.Key == Key.O)
            {
                OnOpen(null, new RoutedEventArgs());
            }
            else if (e.Key == Key.N)
            {
                Model.NewScriptCommand.Execute(null);
            }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                OnSaveAs(null, new RoutedEventArgs());
            }
            else
            {
                OnSave(null, new RoutedEventArgs());
            }
            return;
        }
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || FocusManager?.GetFocusedElement() is TextBox or Button or ComboBox or ComboBoxItem or ToggleButton or Slider)
        {
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Model.AddLineCommand.Execute(null);
            FocusLine(Model.SelectedLine);
        }
        else if (e.Key == Key.S && EditorArea.TrySplit())
        {
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            e.Handled = true;
            Model.TogglePlaybackCommand.Execute(null);
        }
    }

    private MainViewModel Model => (MainViewModel)DataContext!;

    /// <summary>
    /// Dev check: DIFFTTS_SNAPSHOT=&lt;png&gt; saves an image of this window a few seconds after start and quits.
    /// DIFFTTS_SNAPSHOT_THEME=light|dark and DIFFTTS_SNAPSHOT_SELECT=&lt;line index&gt; set the theme and the selected line first.
    /// DIFFTTS_SNAPSHOT_EDITOR=&lt;height&gt; sets the height of the phrase editor.
    /// DIFFTTS_SNAPSHOT_RENDER=1 renders the selected line, then DIFFTTS_SNAPSHOT_PITCH=&lt;semitones&gt; changes its pitch and renders again.
    /// DIFFTTS_SNAPSHOT_LANE=&lt;abbr&gt; shows that curve (for example tenc) in the editor's bottom lane after the render.
    /// DIFFTTS_SNAPSHOT_EDIT=1 edits the rendered line (phoneme, boundary, pitch handle) and renders it again.
    /// DIFFTTS_SNAPSHOT_CURSOR=&lt;ms&gt; and DIFFTTS_SNAPSHOT_PLAYHEAD=&lt;ms&gt; draw the editor's start cursor and playhead.
    /// DIFFTTS_SNAPSHOT_SAVE=&lt;dttsx&gt; saves the script after that.
    /// DIFFTTS_SNAPSHOT_EXPORT=&lt;wav&gt; renders every line and exports the mix.
    /// </summary>
    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ScriptPanel.Focus();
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
        if (double.TryParse(Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_EDITOR"), System.Globalization.CultureInfo.InvariantCulture, out var editor))
        {
            Workspace.RowDefinitions[2].Height = new GridLength(editor);
        }
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_RENDER") == "1" && Model.SelectedLine is { } toRender)
        {
            await Model.RenderLineCommand.ExecuteAsync(toRender);
            if (double.TryParse(Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_PITCH"), System.Globalization.CultureInfo.InvariantCulture, out var pitch))
            {
                toRender.PitchShift = pitch;
                await Model.RenderLineCommand.ExecuteAsync(toRender);
            }
        }
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_LANE") is { Length: > 0 } lane)
        {
            EditorArea.ShowLane(lane);
        }
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_EDIT") == "1" && Model.SelectedLine is { Take: { } take } edited)
        {
            // Replaces the first phoneme, moves a boundary and lifts one pitch handle, then renders the result.
            var symbols = await Model.PhonemesAsync(edited);
            Serilog.Log.Information("Phoneme list of {Voice}: {Count} symbols", edited.Voice.Name, symbols.Count);
            var first = take.Phrases[0];
            var other = symbols.First(s => s != first.Layout.Phonemes[1].Symbol && !s.Contains("SP", StringComparison.Ordinal) && !s.Contains("AP", StringComparison.Ordinal));
            var replaced = await Model.EditAsync(edited, g2p => PhraseEdits.ReplacePhoneme(first, 1, other, g2p));
            if (replaced is not null)
            {
                replaced = PhraseEdits.SetPitchOffset(PhraseEdits.MoveBoundary(replaced, 3, 40), 3, 4);
                if (edited.Voice.Colors.Where(c => c.Speaker is not null).Skip(1).FirstOrDefault() is { } other2)
                {
                    replaced = PhraseEdits.SetWordColor(replaced, replaced.Layout.Words.Count - 1, other2.Speaker!.Replace('\\', '/').Split('/')[^1]);
                }
                edited.Edit([replaced, .. take.Phrases.Skip(1)]);
                await Model.RenderLineCommand.ExecuteAsync(edited);
            }
        }
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_SAVE") is { Length: > 0 } save)
        {
            Model.Save(save);
        }
        if (Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_EXPORT") is { Length: > 0 } wav)
        {
            await Model.Export(wav);
            Model.SelectedLine = Model.Lines.LastOrDefault();
        }
        if (this.GetVisualDescendants().OfType<Controls.PhraseEditor>().FirstOrDefault() is { } timeline)
        {
            if (double.TryParse(Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_CURSOR"), System.Globalization.CultureInfo.InvariantCulture, out var cursorMs))
            {
                timeline.SetCursor(cursorMs);
            }
            if (double.TryParse(Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT_PLAYHEAD"), System.Globalization.CultureInfo.InvariantCulture, out var playheadMs))
            {
                timeline.SetPlayhead(playheadMs);
            }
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
            Workspace.RowDefinitions[2].Height = new GridLength(Math.Clamp(model.Settings.EditorHeight, 120, 700));
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // The splitter sets the row height in pixels; keep it for the next start.
        if (DataContext is MainViewModel model && Environment.GetEnvironmentVariable("DIFFTTS_SNAPSHOT") is not { Length: > 0 })
        {
            var height = Workspace.RowDefinitions[2].ActualHeight;
            if (height > 0 && Math.Abs(height - model.Settings.EditorHeight) > 1)
            {
                model.UpdateSettings(model.Settings with { EditorHeight = height });
            }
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

    /// <summary>Enter adds a line after this one; Delete or Backspace in an empty line removes it; Shift+Enter is left to the text box.</summary>
    private void OnLineKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: LineViewModel line } box)
        {
            return;
        }
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            Model.SelectedLine = line;
            Model.AddLineCommand.Execute(null);
            FocusLine(Model.SelectedLine);
        }
        else if (e.Key is Key.Delete or Key.Back && string.IsNullOrEmpty(box.Text) && Model.Lines.Count > 1)
        {
            e.Handled = true;
            var index = Model.Lines.IndexOf(line);
            Model.RemoveLineCommand.Execute(line);
            FocusLine(Model.Lines[Math.Clamp(e.Key == Key.Back ? index - 1 : index, 0, Model.Lines.Count - 1)]);
        }
    }

    /// <summary>
    /// A line's text box holds one row, so a paste with several rows (or one that is too long) would be cut to its first row. Instead every non-empty row becomes
    /// a line of its own after this one, with this line's voice, color and settings; empty rows are dropped, long rows are split at sentence ends.
    /// </summary>
    private async void OnLinePaste(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: LineViewModel line } box)
        {
            return;
        }
        e.Handled = true;
        string? text = null;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && await clipboard.TryGetDataAsync() is { } data)
        {
            using (data)
            {
                text = await data.TryGetTextAsync();
            }
        }
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        var current = box.Text ?? "";
        var start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, current.Length);
        var end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), start, current.Length);
        var before = current[..start];
        var after = current[end..];
        var lines = ScriptText.NeedsSplitting(text) ? ScriptText.ToLines(text) : [text];
        if (lines.Count == 0)
        {
            return;
        }
        if (lines.Count == 1)
        {
            box.Text = before + lines[0] + after;
            box.CaretIndex = before.Length + lines[0].Length;
            return;
        }
        line.Text = before + lines[0];
        var next = Model.InsertLinesAfter(line, [.. lines.Skip(1).SkipLast(1), lines[^1] + after]);
        FocusLine(next);
    }

    private void FocusLine(LineViewModel? line)
    {
        if (line is null)
        {
            return;
        }
        Model.SelectedLine = line;
        Dispatcher.UIThread.Post(() =>
        {
            if (LinesList.ContainerFromItem(line) is { } container)
            {
                container.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    private LineViewModel? dragged;

    /// <summary>Reordering follows the pointer over the list; the list keeps the capture because rows are rebuilt when they move.</summary>
    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: LineViewModel line } && e.GetCurrentPoint(LinesList).Properties.IsLeftButtonPressed)
        {
            dragged = line;
            line.IsDragging = true;
            Model.SelectedLine = line;
            e.Pointer.Capture(LinesList);
            e.Handled = true;
        }
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (dragged is null)
        {
            return;
        }
        var y = e.GetPosition(LinesList).Y;
        var from = Model.Lines.IndexOf(dragged);
        for (var i = 0; i < Model.Lines.Count; i++)
        {
            if (LinesList.ContainerFromIndex(i) is { } container && container.TranslatePoint(default, LinesList) is { } top && y >= top.Y && y < top.Y + container.Bounds.Height)
            {
                if (i != from)
                {
                    Model.Lines.Move(from, i);
                }
                break;
            }
        }
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (dragged is not null)
        {
            dragged.IsDragging = false;
            dragged = null;
            e.Pointer.Capture(null);
        }
    }

    private void OnLineFocused(object? sender, FocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: LineViewModel line })
        {
            Model.SelectedLine = line;
        }
    }

    private void OnRemoveVoice(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: VoiceItem voice })
        {
            Model.RemoveVoice(voice);
        }
    }

    private async void OnEditVoice(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: VoiceItem voice })
        {
            var dialog = new EditVoiceWindow(voice);
            if (await dialog.ShowDialog<bool>(this))
            {
                Model.EditVoice(voice, dialog.VoiceName, dialog.IconPath, dialog.PortraitPath);
            }
        }
    }

    private async void OnAddVoice(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Strings.Get("Dialog.PickSinger") });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            var found = await Task.Run(() => SingerScanner.Find(path));
            var fresh = found.Where(d => !Model.HasVoiceAt(d)).ToList();
            if (found.Count == 0)
            {
                Model.Status = Strings.Get("Status.NoSingersFound");
            }
            else if (fresh.Count == 0)
            {
                Model.Status = Strings.Get("Status.SingersAlreadyAdded");
            }
            else
            {
                var chosen = fresh.Count == 1 ? fresh : await new PickSingersWindow(path, fresh).ShowDialog<List<string>?>(this);
                foreach (var dir in chosen ?? [])
                {
                    Model.AddVoice(dir, select: dir == chosen![^1]);
                }
            }
        }
        ScriptPanel.Focus();
    }

    /// <summary>A click on empty script space takes focus away from buttons so Enter and Space reach the window handler.</summary>
    private void OnScriptPanelPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not TextBox)
        {
            ScriptPanel.Focus();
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
        if (Model.ScriptPath is { } path)
        {
            Model.Save(path);
        }
        else
        {
            await SaveAs();
        }
    }

    private async void OnSaveAs(object? sender, RoutedEventArgs e) => await SaveAs();

    private async Task SaveAs()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            DefaultExtension = DttsScript.Extension,
            SuggestedFileName = Path.GetFileName(Model.ScriptPath ?? "script" + DttsScript.Extension),
            FileTypeChoices = [new FilePickerFileType(Strings.Get("Dialog.Script")) { Patterns = ["*" + DttsScript.Extension] }],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            Model.Save(path.EndsWith(DttsScript.Extension, StringComparison.OrdinalIgnoreCase) ? path : path + DttsScript.Extension);
        }
    }

    private async void OnExportSeparate(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Strings.Get("Dialog.PickExportFolder") });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            await Model.ExportSeparate(path);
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

    private async void OnExportUstx(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            DefaultExtension = ".ustx",
            SuggestedFileName = Path.GetFileNameWithoutExtension(Model.ScriptPath ?? "difftts") + ".ustx",
            FileTypeChoices = [new FilePickerFileType(Strings.Get("Dialog.Ustx")) { Patterns = ["*.ustx"] }],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            await Model.Export(path.EndsWith(".ustx", StringComparison.OrdinalIgnoreCase) ? path : path + ".ustx");
        }
    }

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        using var settings = Model.CreateSettingsModel();
        var dialog = new SettingsWindow { DataContext = settings };
        if (await dialog.ShowDialog<bool>(this))
        {
            Model.UpdateSettings(settings.ToSettings());
        }
        else
        {
            settings.RevertLanguage();
        }
    }
}
