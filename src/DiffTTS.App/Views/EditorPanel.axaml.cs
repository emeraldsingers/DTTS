using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DiffTTS.App.Services;
using DiffTTS.App.ViewModels;
using DiffTTS.Core.Editing;
using DiffTTS.Core.Synthesis;

namespace DiffTTS.App.Views;

/// <summary>The phrase editor under the script: shows the take of the selected line and applies edits to it.</summary>
public sealed partial class EditorPanel : UserControl
{
    private LineViewModel? line;
    private (int Phrase, int Index)? editing;
    private bool committing;
    private bool opening;
    private bool needFit = true;

    public EditorPanel()
    {
        InitializeComponent();
        Scroller.ScrollChanged += (_, _) =>
        {
            Editor.ViewX = Scroller.Offset.X;
            Editor.InvalidateVisual();
        };
        Scroller.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        Editor.Edited += phrases => line?.Edit(phrases);
        Editor.CursorRequested += seconds =>
        {
            if (Model is { } model)
            {
                model.CursorSeconds = seconds;
            }
        };
        Editor.PhonemeActivated += OnPhonemeActivated;
        Editor.WordActivated += OnWordActivated;
        PhonemeBox.KeyDown += (_, e) => OnBoxKey(e, () => CommitPhoneme(PhonemeBox.Text));
        PhonemeBox.SelectionChanged += (_, _) =>
        {
            if (!opening && PhonemeBox.SelectedItem is string chosen)
            {
                CommitPhoneme(chosen);
            }
        };
        WordBox.KeyDown += (_, e) => OnBoxKey(e, () => CommitWord(WordBox.Text));
        PhonemeBox.LostFocus += (_, _) => Hide();
        WordBox.LostFocus += (_, _) => Hide();
    }

    private MainViewModel? Model => DataContext as MainViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Model is { } model)
        {
            model.PropertyChanged += OnModelChanged;
            Attach(model.SelectedLine);
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        var model = Model!;
        if (e.PropertyName == nameof(MainViewModel.SelectedLine))
        {
            Attach(model.SelectedLine);
            Editor.SetCursor(-1);
        }
        else if (e.PropertyName is nameof(MainViewModel.PlayheadSeconds) or nameof(MainViewModel.PlayingLine))
        {
            Editor.SetPlayhead(model.PlayingLine is not null && model.PlayingLine == line ? model.PlayheadSeconds * 1000 : -1);
        }
    }

    private void Attach(LineViewModel? next)
    {
        if (line is not null)
        {
            line.PropertyChanged -= OnLineChanged;
        }
        line = next;
        needFit = true;
        if (line is not null)
        {
            line.PropertyChanged += OnLineChanged;
        }
        Hide();
        Refresh();
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LineViewModel.Take) or nameof(LineViewModel.PitchShift) or nameof(LineViewModel.Range))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        var take = line?.Take;
        Scroller.IsVisible = take is not null;
        EmptyText.IsVisible = take is null;
        if (line is null || take is null)
        {
            Editor.SetTake(null, new PitchSettings(), 0);
            return;
        }
        var prosody = line.Voice.Preset.Prosody;
        var settings = prosody.ToPitchSettings() with { CenterMidi = prosody.BaseMidi + (float)line.PitchShift, Range = (float)line.Range };
        Editor.Accent = line.Voice.Chip;
        Editor.SetTake(take, settings, (float)line.PitchShift - take.PitchShift);
        if (needFit)
        {
            needFit = false;
            Dispatcher.UIThread.Post(() => Editor.FitTo(Scroller.Bounds.Width), DispatcherPriority.Loaded);
        }
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!Editor.HasTake)
        {
            return;
        }
        e.Handled = true;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var viewX = Scroller.Offset.X;
            var offset = Editor.Zoom(e.Delta.Y > 0 ? 1.18 : 1 / 1.18, e.GetPosition(Editor).X, viewX);
            Dispatcher.UIThread.Post(() => Scroller.Offset = new Vector(Math.Max(0, offset), 0), DispatcherPriority.Loaded);
        }
        else
        {
            Scroller.Offset = new Vector(Math.Max(0, Scroller.Offset.X - e.Delta.Y * 80), 0);
        }
    }

    private async void OnPhonemeActivated(int phrase, int index, Rect rect)
    {
        if (Model is not { } model || line is null || Editor.Phrase(phrase) is not { } timed)
        {
            return;
        }
        var list = await model.PhonemesAsync(line);
        editing = (phrase, index);
        opening = true;
        Place(PhonemeBox, rect);
        PhonemeBox.ItemsSource = list;
        PhonemeBox.Text = timed.Layout.Phonemes[index].Symbol;
        PhonemeBox.IsVisible = true;
        PhonemeBox.Focus();
        PhonemeBox.IsDropDownOpen = true;
        Dispatcher.UIThread.Post(() => opening = false, DispatcherPriority.Background);
    }

    private void OnWordActivated(int phrase, int word, Rect rect)
    {
        if (Editor.Phrase(phrase) is not { } timed)
        {
            return;
        }
        editing = (phrase, word);
        Place(WordBox, rect);
        WordBox.Text = string.Join(' ', timed.Layout.Words[word].Phonemes);
        WordBox.IsVisible = true;
        WordBox.Focus();
        WordBox.SelectAll();
    }

    private void Place(Control box, Rect rect)
    {
        var at = Editor.TranslatePoint(rect.TopLeft, Overlay) ?? default;
        Canvas.SetLeft(box, at.X);
        Canvas.SetTop(box, at.Y + rect.Height + 2);
        box.Width = Math.Max(rect.Width, 120);
    }

    private void Hide()
    {
        PhonemeBox.IsVisible = false;
        WordBox.IsVisible = false;
        editing = null;
    }

    private void OnBoxKey(KeyEventArgs e, Action commit)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            commit();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Hide();
            Editor.Focus();
        }
    }

    private async void CommitPhoneme(string? symbol)
    {
        if (committing || editing is not { } target || Model is not { } model || line is null || Editor.Phrase(target.Phrase) is not { } timed || string.IsNullOrWhiteSpace(symbol))
        {
            return;
        }
        committing = true;
        var current = line;
        Hide();
        try
        {
            if (symbol.Trim() != timed.Layout.Phonemes[target.Index].Symbol
                && await model.EditAsync(current, g2p => PhraseEdits.ReplacePhoneme(timed, target.Index, symbol.Trim(), g2p)) is { } edited && current == line)
            {
                Editor.Replace(target.Phrase, edited);
            }
        }
        finally
        {
            committing = false;
        }
    }

    private async void CommitWord(string? text)
    {
        if (committing || editing is not { } target || Model is not { } model || line is null || Editor.Phrase(target.Phrase) is not { } timed)
        {
            return;
        }
        committing = true;
        var current = line;
        Hide();
        try
        {
            var symbols = (text ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (symbols.Length > 0 && !symbols.SequenceEqual(timed.Layout.Words[target.Index].Phonemes)
                && await model.EditAsync(current, g2p => PhraseEdits.SetWordPhonemes(timed, target.Index, symbols, g2p)) is { } edited && current == line)
            {
                Editor.Replace(target.Phrase, edited);
            }
        }
        finally
        {
            committing = false;
        }
    }
}
