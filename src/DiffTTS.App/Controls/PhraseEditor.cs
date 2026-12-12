using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DiffTTS.App.Services;
using DiffTTS.Core.Editing;
using DiffTTS.Core.Synthesis;

namespace DiffTTS.App.Controls;

/// <summary>
/// Time line of one line of the script: ruler, words, phonemes (width = duration) and a pitch lane with one handle per phoneme.
/// The control edits a copy of the phrases and reports every change through <see cref="Edited"/>.
/// </summary>
public sealed class PhraseEditor : Control
{
    private const double RulerHeight = 22;
    private const double WordsHeight = 26;
    private const double PhonemesHeight = 32;
    private const double ColorRowHeight = 15;
    private const double ColorPointRadius = 5;
    private const double ColorTop = RulerHeight + WordsHeight + PhonemesHeight;
    private const double GrabPixels = 5;
    private const double HandleRadius = 5.5;

    private sealed class PhraseView
    {
        public required int Index { get; init; }
        public required TimedPhrase Timed { get; init; }
        public required double StartMs { get; init; }

        /// <summary>Start of every layout phoneme in line time (index 0 is the leading SP and has no length).</summary>
        public required double[] Begin { get; init; }

        public required double EndMs { get; init; }
        public required float[] Base { get; init; }
        public required float[] Full { get; init; }
    }

    private enum DragKind
    {
        None,
        Boundary,
        Pitch,
        ColorMove,
        ColorSweep,
    }

    private LineTake? take;
    private List<TimedPhrase> phrases = [];
    private List<PhraseView> views = [];
    private PitchSettings pitch = new();
    private float groupShift;
    private double ppms = 0.3;
    private double totalMs;
    private double pitchMin = 48;
    private double pitchMax = 72;
    private DragKind drag;
    private int dragPhrase;
    private int dragIndex;
    private double dragStartX;
    private double dragStartY;
    private float dragStartOffset;
    private TimedPhrase? dragOrigin;
    private (int Phrase, int Index)? selected;
    private (int Phrase, int Index)? hover;
    private readonly HashSet<(int Phrase, int Index)> colorSelection = [];
    private List<TimedPhrase> colorOrigin = [];
    private (int Phrase, int Index) sweepAnchor;
    private Dictionary<string, IBrush> brushes = [];
    private bool notifying;

    public PhraseEditor()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
        ActualThemeVariantChanged += (_, _) =>
        {
            brushes = [];
            InvalidateVisual();
        };
    }

    /// <summary>Raised with the new sentences after the user moved a boundary or a pitch handle.</summary>
    public event Action<IReadOnlyList<TimedPhrase>>? Edited;

    /// <summary>Raised on a double click on a phoneme: sentence, layout index, bounds in this control.</summary>
    public event Action<int, int, Rect>? PhonemeActivated;

    /// <summary>Raised on a double click on a word: sentence, word index, bounds in this control.</summary>
    public event Action<int, int, Rect>? WordActivated;

    /// <summary>Raised when the ruler is clicked, with the time in seconds.</summary>
    public event Action<double>? CursorRequested;

    /// <summary>The voice colors a word can take: speaker name as stored with the word, and the label to show.</summary>
    public IReadOnlyList<(string Key, string Label)> VoiceColors
    {
        get => voiceColors;
        set
        {
            voiceColors = value;
            colorBrushes.Clear();
        }
    }

    private IReadOnlyList<(string Key, string Label)> voiceColors = [];

    /// <summary>Voice color of the line.</summary>
    public IBrush? Accent { get; set; }

    /// <summary>Start point of playback in ms, drawn on the ruler; negative hides it.</summary>
    public double CursorMs { get; private set; } = -1;

    /// <summary>Playback position in ms; negative hides it.</summary>
    public double PlayheadMs { get; private set; } = -1;

    /// <summary>First visible x (set by the scroller) so note names stay on screen.</summary>
    public double ViewX { get; set; }

    public double PixelsPerMs
    {
        get => ppms;
        set
        {
            ppms = Math.Clamp(value, 0.03, 2.5);
            UpdateSize();
            InvalidateVisual();
        }
    }

    public bool HasTake => take is not null;

    public void SetCursor(double ms)
    {
        CursorMs = ms;
        InvalidateVisual();
    }

    public void SetPlayhead(double ms)
    {
        PlayheadMs = ms;
        InvalidateVisual();
    }

    /// <summary>Shows a take. <paramref name="groupShift"/> moves the group tones to the line's current pitch shift.</summary>
    public void SetTake(LineTake? value, PitchSettings pitchSettings, float shift)
    {
        if (!notifying)
        {
            colorSelection.Clear();
        }
        if (notifying)
        {
            // The owner is answering an edit made here; this control already shows it.
            return;
        }
        take = value;
        pitch = pitchSettings;
        groupShift = shift;
        phrases = value is null ? [] : [.. value.Phrases];
        if (value is null || selected is { } kept && kept.Phrase >= phrases.Count)
        {
            selected = null;
        }
        Rebuild(rescale: drag == DragKind.None);
    }

    /// <summary>Keeps the zoom when the pointer is at <paramref name="anchorX"/>: returns the new scroll offset.</summary>
    public double Zoom(double factor, double anchorX, double viewX)
    {
        var anchorMs = anchorX / ppms;
        PixelsPerMs = ppms * factor;
        return anchorMs * ppms - (anchorX - viewX);
    }

    /// <summary>Zooms so that the whole line fits a view of <paramref name="width"/> pixels (within sensible limits).</summary>
    public void FitTo(double width)
    {
        if (totalMs > 0 && width > 100)
        {
            PixelsPerMs = Math.Clamp((width - 40) / totalMs, 0.12, 0.8);
        }
    }

    private IBrush Brush(string key)
    {
        if (!brushes.TryGetValue(key, out var brush))
        {
            brush = this.TryFindResource(key, ActualThemeVariant, out var found) && found is IBrush b ? b : Avalonia.Media.Brushes.Gray;
            brushes[key] = brush;
        }
        return brush;
    }

    private void UpdateSize()
    {
        Width = Math.Max(100, totalMs * ppms + 40);
    }

    /// <summary>Recomputes where everything sits. The pitch range is kept while a handle is being dragged so the lane does not rescale under the pointer.</summary>
    private void Rebuild(bool rescale, bool expandOnly = false)
    {
        views = [];
        if (take is null)
        {
            totalMs = 0;
            UpdateSize();
            InvalidateVisual();
            return;
        }
        var tmp = take with { Phrases = phrases };
        var starts = tmp.Starts();
        double end = 0;
        for (var k = 0; k < phrases.Count; k++)
        {
            var timed = phrases[k];
            var begin = new double[timed.DurationsMs.Length];
            begin[0] = starts[k];
            var at = starts[k];
            for (var j = 1; j < begin.Length; j++)
            {
                begin[j] = at;
                at += timed.DurationsMs[j];
            }
            var shifted = timed.Shifted(groupShift);
            views.Add(new PhraseView
            {
                Index = k,
                Timed = timed,
                StartMs = starts[k],
                Begin = begin,
                EndMs = at,
                Base = PhraseRenderer.PreviewPitch(shifted, pitch, take.FrameMs, withOffsets: false),
                Full = PhraseRenderer.PreviewPitch(shifted, pitch, take.FrameMs),
            });
            end = at + DsHeadTailMs();
        }
        totalMs = end;
        if (rescale)
        {
            var all = views.SelectMany(v => v.Full.Concat(v.Base)).Where(v => !float.IsNaN(v)).ToList();
            if (all.Count > 0 && expandOnly)
            {
                // After an edit the lane only grows, and only when a value gets close to its edge, so handles stay where the pointer left them.
                if (all.Min() - 1 < pitchMin)
                {
                    pitchMin = Math.Floor(all.Min()) - 3;
                }
                if (all.Max() + 1 > pitchMax)
                {
                    pitchMax = Math.Ceiling(all.Max()) + 3;
                }
            }
            else if (all.Count > 0)
            {
                var low = Math.Floor(all.Min()) - 2;
                var high = Math.Ceiling(all.Max()) + 2;
                if (high - low < 14)
                {
                    var middle = (high + low) / 2;
                    low = middle - 7;
                    high = middle + 7;
                }
                pitchMin = low;
                pitchMax = high;
            }
        }
        UpdateSize();
        InvalidateVisual();
    }

    private double DsHeadTailMs() => take is null ? 0 : DiffTTS.Core.DiffSinger.DsPhrase.TailFrames * take.FrameMs;

    /// <summary>The color canvas has a row for the line's own color and one for every voice color.</summary>
    private double ColorHeight => (1 + Math.Max(1, VoiceColors.Count)) * ColorRowHeight + 4;

    private double PitchTop => ColorTop + ColorHeight + 6;

    private double YOf(double midi) => PitchTop + (Bounds.Height - PitchTop - 6) * (pitchMax - midi) / (pitchMax - pitchMin);

    private double MidiOf(double y) => pitchMax - (y - PitchTop) / (Bounds.Height - PitchTop - 6) * (pitchMax - pitchMin);

    private double SemitonesPerPixel => (pitchMax - pitchMin) / Math.Max(1, Bounds.Height - PitchTop - 6);

    private double X(double ms) => ms * ppms;

    private static string Short(string symbol) => symbol.Contains('/', StringComparison.Ordinal) ? symbol[(symbol.IndexOf('/', StringComparison.Ordinal) + 1)..] : symbol;

    private static FormattedText Text(string text, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brush("Brush.Bg0"), bounds);
        if (take is null || views.Count == 0)
        {
            return;
        }
        var left = ViewX - 4;
        var right = ViewX + ((Parent as Control)?.Bounds.Width ?? bounds.Width) + 8;
        DrawPitchGrid(context, bounds);
        DrawRuler(context, left, right);
        foreach (var view in views)
        {
            DrawWords(context, view, left, right);
            DrawPhonemes(context, view, left, right);
            DrawColors(context, view, left, right);
            DrawPitch(context, view, left, right);
        }
        context.DrawLine(new Pen(Brush("Brush.Line"), 1), new Point(0, ColorTop + ColorHeight + 3), new Point(bounds.Width, ColorTop + ColorHeight + 3));
        DrawMarkers(context, bounds);
    }

    private void DrawRuler(DrawingContext context, double left, double right)
    {
        context.FillRectangle(Brush("Brush.Bg1"), new Rect(0, 0, Bounds.Width, RulerHeight));
        var steps = new double[] { 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000 };
        var step = steps.FirstOrDefault(s => s * ppms >= 70, steps[^1]);
        var minor = step / 5;
        var pen = new Pen(Brush("Brush.TextDim"), 1);
        for (var t = Math.Floor(left / ppms / minor) * minor; t * ppms <= right; t += minor)
        {
            var x = X(t);
            var major = Math.Abs(t % step) < 1e-6 || Math.Abs(t % step - step) < 1e-6;
            context.DrawLine(pen, new Point(x, RulerHeight - (major ? 9 : 4)), new Point(x, RulerHeight));
            if (major)
            {
                var label = Text(FormattableString.Invariant($"{t / 1000:0.0##}"), 10, Brush("Brush.TextDim"));
                context.DrawText(label, new Point(x + 3, 2));
            }
        }
    }

    private void DrawWords(DrawingContext context, PhraseView view, double left, double right)
    {
        var layout = view.Timed.Layout;
        var top = RulerHeight + 2;
        for (var w = 0; w < layout.Words.Count; w++)
        {
            var indexes = Enumerable.Range(1, layout.Phonemes.Count - 1).Where(i => layout.Phonemes[i].WordIndex == w).ToList();
            if (indexes.Count == 0)
            {
                continue;
            }
            var x0 = X(view.Begin[indexes[0]]);
            var x1 = X(view.Begin[indexes[^1]] + view.Timed.DurationsMs[indexes[^1]]);
            if (x1 < left || x0 > right)
            {
                continue;
            }
            var pause = layout.Words[w].Kind == DiffTTS.Core.Text.TokenKind.Pause;
            var rect = new Rect(x0 + 0.5, top, Math.Max(2, x1 - x0 - 1), WordsHeight - 4);
            context.DrawRectangle(pause ? Brush("Brush.Bg2") : Brush("Brush.Bg3"), null, rect, 4, 4);
            DrawClipped(context, pause ? "" : layout.Words[w].Text, rect, Brush("Brush.Text"), 12);
        }
    }

    private void DrawPhonemes(DrawingContext context, PhraseView view, double left, double right)
    {
        var layout = view.Timed.Layout;
        var top = RulerHeight + WordsHeight + 2;
        for (var j = 1; j < layout.Phonemes.Count; j++)
        {
            var x0 = X(view.Begin[j]);
            var x1 = X(view.Begin[j] + view.Timed.DurationsMs[j]);
            if (x1 < left || x0 > right)
            {
                continue;
            }
            var phoneme = layout.Phonemes[j];
            var rect = new Rect(x0 + 0.5, top, Math.Max(2, x1 - x0 - 1), PhonemesHeight - 4);
            IBrush fill = phoneme.IsPause ? Brush("Brush.Bg2") : Accent ?? Brush("Brush.Accent");
            var isSelected = selected == (view.Index, j);
            var isHover = hover == (view.Index, j);
            using (context.PushOpacity(phoneme.IsPause ? 1 : phoneme.IsVowel ? 0.62 : 0.34))
            {
                context.DrawRectangle(fill, null, rect, 4, 4);
            }
            if (isSelected || isHover)
            {
                context.DrawRectangle(null, new Pen(isSelected ? Brush("Brush.Accent") : Brush("Brush.TextDim"), isSelected ? 2 : 1), rect, 4, 4);
            }
            DrawClipped(context, Short(phoneme.Symbol), rect, Brush("Brush.Text"), 12);
        }
    }

    /// <summary>Row of a voice color in the canvas: 0 is the line's own color, then one row per voice color.</summary>
    private int ColorRowOf(string? key)
    {
        var index = key is null ? -1 : VoiceColors.ToList().FindIndex(c => c.Key == key);
        return index + 1;
    }

    private static double ColorRowY(int row) => ColorTop + 2 + (row + 0.5) * ColorRowHeight;

    private string? ColorOfRow(int row) => row <= 0 || row > VoiceColors.Count ? null : VoiceColors[row - 1].Key;

    private double ColorPointX(PhraseView view, int phoneme) => X(view.Begin[phoneme] + view.Timed.DurationsMs[phoneme] / 2);

    /// <summary>
    /// Voice color canvas (CLR, as in OpenUtau's expression lane): every phoneme has a point, and the row of the point is its voice color.
    /// Drag a point (or Shift-selected points) up and down to change the color; a click in a row sets the phoneme under it.
    /// </summary>
    private void DrawColors(DrawingContext context, PhraseView view, double left, double right)
    {
        var layout = view.Timed.Layout;
        var rows = 1 + Math.Max(1, VoiceColors.Count);
        if (view.Index == 0)
        {
            for (var r = 0; r < rows; r++)
            {
                var band = new Rect(0, ColorTop + 2 + r * ColorRowHeight, Bounds.Width, ColorRowHeight);
                if (r % 2 == 0)
                {
                    context.FillRectangle(Brush("Brush.Bg1"), band);
                }
                var label = r == 0 ? Strings.Get("Editor.LineColor") : VoiceColors[r - 1].Label;
                context.DrawText(Text(label, 10, Brush("Brush.TextDim")), new Point(ViewX + 4, band.Y + 1));
            }
        }
        var line = new Pen(Brush("Brush.TextDim"), 1);
        Point? previous = null;
        for (var i = 1; i < layout.Phonemes.Count; i++)
        {
            if (layout.Phonemes[i].IsPause)
            {
                previous = null;
                continue;
            }
            var center = new Point(ColorPointX(view, i), ColorRowY(ColorRowOf(view.Timed.ColorOf(i))));
            if (previous is { } last && center.X >= left && last.X <= right)
            {
                context.DrawLine(line, last, center);
            }
            previous = center;
        }
        for (var i = 1; i < layout.Phonemes.Count; i++)
        {
            var x = ColorPointX(view, i);
            if (layout.Phonemes[i].IsPause || x < left || x > right)
            {
                continue;
            }
            var key = view.Timed.ColorOf(i);
            var center = new Point(x, ColorRowY(ColorRowOf(key)));
            var picked = colorSelection.Contains((view.Index, i));
            context.DrawEllipse(key is null ? Brush("Brush.Bg0") : ColorBrush(key), new Pen(picked ? Brush("Brush.Accent") : key is null ? Brush("Brush.TextDim") : Brush("Brush.Text"), picked ? 2.5 : 1.2), center, ColorPointRadius, ColorPointRadius);
        }
    }

    private (double Left, double Right)? WordBounds(PhraseView view, int word)
    {
        var layout = view.Timed.Layout;
        var first = -1;
        var last = -1;
        for (var i = 1; i < layout.Phonemes.Count; i++)
        {
            if (layout.Phonemes[i].WordIndex == word)
            {
                first = first < 0 ? i : first;
                last = i;
            }
        }
        return first < 0 ? null : (X(view.Begin[first]), X(view.Begin[last] + view.Timed.DurationsMs[last]));
    }

    private readonly Dictionary<string, IBrush> colorBrushes = [];

    /// <summary>A stable color for each voice color of the line (by its place in the list).</summary>
    private IBrush ColorBrush(string key)
    {
        if (!colorBrushes.TryGetValue(key, out var brush))
        {
            var index = Math.Max(0, VoiceColors.ToList().FindIndex(c => c.Key == key));
            brush = new SolidColorBrush(new HslColor(1, index * 67 % 360 + 20, 0.5, 0.4).ToRgb());
            colorBrushes[key] = brush;
        }
        return brush;
    }

    private static void DrawClipped(DrawingContext context, string text, Rect rect, IBrush brush, double size)
    {
        if (text.Length == 0 || rect.Width < 10)
        {
            return;
        }
        var formatted = Text(text, size, brush);
        using (context.PushClip(rect))
        {
            context.DrawText(formatted, new Point(rect.X + Math.Max(3, (rect.Width - formatted.Width) / 2), rect.Y + (rect.Height - formatted.Height) / 2));
        }
    }

    private void DrawPitchGrid(DrawingContext context, Rect bounds)
    {
        var rowHeight = Math.Abs(YOf(0) - YOf(1));
        var low = (int)Math.Floor(pitchMin);
        var high = (int)Math.Ceiling(pitchMax);
        for (var n = low; n <= high; n++)
        {
            if (((n % 12) + 12) % 12 is 1 or 3 or 6 or 8 or 10)
            {
                context.FillRectangle(Brush("Brush.Grid"), new Rect(0, YOf(n + 0.5), bounds.Width, rowHeight));
            }
        }
        for (var n = low; n <= high; n++)
        {
            var octave = ((n % 12) + 12) % 12 == 0;
            context.DrawLine(new Pen(octave ? Brush("Brush.GridStrong") : Brush("Brush.Grid"), 1), new Point(0, YOf(n)), new Point(bounds.Width, YOf(n)));
        }
        var names = new[] { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        for (var n = low; n <= high; n++)
        {
            var octave = ((n % 12) + 12) % 12 == 0;
            if (octave || rowHeight >= 14)
            {
                var label = Text($"{names[((n % 12) + 12) % 12]}{n / 12 - 1}", 10, octave ? Brush("Brush.Text") : Brush("Brush.TextDim"));
                context.DrawText(label, new Point(ViewX + 4, YOf(n) - label.Height - 1));
            }
        }
    }

    private void DrawPitch(DrawingContext context, PhraseView view, double left, double right)
    {
        var frameMs = take!.FrameMs;
        void Line(float[] curve, IBrush brush, double thickness)
        {
            var points = new List<Point>();
            for (var f = 0; f < curve.Length; f++)
            {
                var ms = view.StartMs + (f + 0.5) * frameMs;
                var x = X(ms);
                if (x < left - 20 || x > right + 20)
                {
                    continue;
                }
                points.Add(new Point(x, YOf(curve[f])));
            }
            if (points.Count < 2)
            {
                return;
            }
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(points[0], false);
                foreach (var p in points.Skip(1))
                {
                    g.LineTo(p);
                }
                g.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(brush, thickness, lineJoin: PenLineJoin.Round), geometry);
        }
        var hasOffsets = view.Timed.PitchOffsets is { } o && o.Any(v => v != 0);
        if (hasOffsets)
        {
            using (context.PushOpacity(0.45))
            {
                Line(view.Base, Brush("Brush.TextDim"), 1.5);
            }
        }
        Line(view.Full, Accent ?? Brush("Brush.Accent"), 2);

        var layout = view.Timed.Layout;
        for (var j = 1; j < layout.Phonemes.Count; j++)
        {
            if (layout.Phonemes[j].IsPause)
            {
                continue;
            }
            var center = HandleCenter(view, j);
            if (center.X < left - 10 || center.X > right + 10)
            {
                continue;
            }
            var offset = view.Timed.PitchOffsets is { } offsets && j < offsets.Length ? offsets[j] : 0;
            var active = drag == DragKind.Pitch && dragPhrase == view.Index && dragIndex == j;
            context.DrawEllipse(offset != 0 || active ? Accent ?? Brush("Brush.Accent") : Brush("Brush.Bg1"), new Pen(Accent ?? Brush("Brush.Accent"), 1.5), center, HandleRadius, HandleRadius);
            if (active)
            {
                var label = Text(FormattableString.Invariant($"{offset:+0.0;-0.0;0.0}"), 11, Brush("Brush.Text"), FontWeight.SemiBold);
                context.DrawText(label, new Point(center.X + 9, center.Y - label.Height / 2));
            }
        }
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private Point HandleCenter(PhraseView view, int j)
    {
        var middle = view.Begin[j] + view.Timed.DurationsMs[j] / 2;
        var frame = Math.Clamp((int)((middle - view.StartMs) / take!.FrameMs), 0, Math.Max(0, view.Full.Length - 1));
        return new Point(X(middle), view.Full.Length == 0 ? YOf(pitchMin) : YOf(view.Full[frame]));
    }

    private void DrawMarkers(DrawingContext context, Rect bounds)
    {
        if (CursorMs >= 0)
        {
            var x = X(CursorMs);
            context.DrawLine(new Pen(Brush("Brush.Accent"), 1, DashStyle.Dash), new Point(x, 0), new Point(x, bounds.Height));
            context.DrawGeometry(Brush("Brush.Accent"), null, Triangle(x, RulerHeight));
        }
        if (PlayheadMs >= 0)
        {
            var x = X(PlayheadMs);
            context.DrawLine(new Pen(Brush("Brush.Cursor"), 1.5), new Point(x, 0), new Point(x, bounds.Height));
        }
    }

    private static StreamGeometry Triangle(double x, double bottom)
    {
        var geometry = new StreamGeometry();
        using var g = geometry.Open();
        g.BeginFigure(new Point(x - 5, bottom - 8), true);
        g.LineTo(new Point(x + 5, bottom - 8));
        g.LineTo(new Point(x, bottom));
        g.EndFigure(true);
        return geometry;
    }

    // Hit testing

    private (int Phrase, int Index)? PhonemeAt(Point p)
    {
        foreach (var view in views)
        {
            for (var j = 1; j < view.Timed.Layout.Phonemes.Count; j++)
            {
                if (p.X >= X(view.Begin[j]) && p.X < X(view.Begin[j] + view.Timed.DurationsMs[j]))
                {
                    return (view.Index, j);
                }
            }
        }
        return null;
    }

    /// <summary>The boundary after phoneme j (or the end of the last phoneme) under the pointer.</summary>
    private (int Phrase, int Index)? BoundaryAt(Point p)
    {
        foreach (var view in views)
        {
            for (var j = 1; j < view.Timed.Layout.Phonemes.Count; j++)
            {
                if (Math.Abs(p.X - X(view.Begin[j] + view.Timed.DurationsMs[j])) <= GrabPixels)
                {
                    return (view.Index, j);
                }
            }
        }
        return null;
    }

    private (int Phrase, int Index)? HandleAt(Point p)
    {
        foreach (var view in views)
        {
            for (var j = 1; j < view.Timed.Layout.Phonemes.Count; j++)
            {
                if (!view.Timed.Layout.Phonemes[j].IsPause && Distance(HandleCenter(view, j), p) <= HandleRadius + 3)
                {
                    return (view.Index, j);
                }
            }
        }
        return null;
    }

    private (int Phrase, int Word)? WordAt(Point p)
    {
        foreach (var view in views)
        {
            var layout = view.Timed.Layout;
            for (var w = 0; w < layout.Words.Count; w++)
            {
                var indexes = Enumerable.Range(1, layout.Phonemes.Count - 1).Where(i => layout.Phonemes[i].WordIndex == w).ToList();
                if (indexes.Count > 0 && p.X >= X(view.Begin[indexes[0]]) && p.X < X(view.Begin[indexes[^1]] + view.Timed.DurationsMs[indexes[^1]]))
                {
                    return (view.Index, w);
                }
            }
        }
        return null;
    }

    private Rect PhonemeRect(int phrase, int j)
    {
        var view = views[phrase];
        return new Rect(X(view.Begin[j]), RulerHeight + WordsHeight + 2, Math.Max(2, X(view.Timed.DurationsMs[j])), PhonemesHeight - 4);
    }

    private Rect WordRect(int phrase, int word)
    {
        var view = views[phrase];
        var layout = view.Timed.Layout;
        var indexes = Enumerable.Range(1, layout.Phonemes.Count - 1).Where(i => layout.Phonemes[i].WordIndex == word).ToList();
        var x0 = X(view.Begin[indexes[0]]);
        return new Rect(x0, RulerHeight + 2, Math.Max(2, X(view.Begin[indexes[^1]] + view.Timed.DurationsMs[indexes[^1]]) - x0), WordsHeight - 4);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (take is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }
        Focus();
        var p = e.GetPosition(this);
        if (p.Y < RulerHeight)
        {
            CursorMs = Math.Max(0, p.X / ppms);
            CursorRequested?.Invoke(CursorMs / 1000);
            InvalidateVisual();
            return;
        }
        if (p.Y < RulerHeight + WordsHeight)
        {
            if (e.ClickCount == 2 && WordAt(p) is { } word)
            {
                WordActivated?.Invoke(word.Phrase, word.Word, WordRect(word.Phrase, word.Word));
            }
            return;
        }
        if (p.Y < RulerHeight + WordsHeight + PhonemesHeight)
        {
            if (BoundaryAt(p) is { } boundary && e.ClickCount < 2)
            {
                BeginDrag(DragKind.Boundary, boundary, p, e);
                return;
            }
            selected = PhonemeAt(p);
            if (e.ClickCount == 2 && selected is { } hit && !views[hit.Phrase].Timed.Layout.Phonemes[hit.Index].IsPause)
            {
                PhonemeActivated?.Invoke(hit.Phrase, hit.Index, PhonemeRect(hit.Phrase, hit.Index));
            }
            InvalidateVisual();
            return;
        }
        if (p.Y < ColorTop + ColorHeight)
        {
            PressColors(p, e);
            return;
        }
        if (HandleAt(p) is { } handle)
        {
            if (e.ClickCount == 2)
            {
                Apply(handle.Phrase, PhraseEdits.SetPitchOffset(views[handle.Phrase].Timed, handle.Index, 0));
                return;
            }
            BeginDrag(DragKind.Pitch, handle, p, e);
        }
    }

    private void PressColors(Point p, PointerPressedEventArgs e)
    {
        if (PhonemeAt(p) is not { } hit || views[hit.Phrase].Timed.Layout.Phonemes[hit.Index].IsPause)
        {
            colorSelection.Clear();
            InvalidateVisual();
            return;
        }
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (shift)
        {
            // Shift selects without changing anything: click toggles a point, dragging sweeps over a range.
            if (!colorSelection.Add(hit))
            {
                colorSelection.Remove(hit);
            }
            sweepAnchor = hit;
            drag = DragKind.ColorSweep;
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }
        if (!colorSelection.Contains(hit))
        {
            colorSelection.Clear();
            colorSelection.Add(hit);
        }
        colorOrigin = [.. phrases];
        drag = DragKind.ColorMove;
        e.Pointer.Capture(this);
        MoveColors(p);
    }

    /// <summary>Puts every selected point on the row under the pointer.</summary>
    private void MoveColors(Point p)
    {
        var row = Math.Clamp((int)Math.Floor((p.Y - ColorTop - 2) / ColorRowHeight), 0, VoiceColors.Count);
        var color = ColorOfRow(row);
        var changed = false;
        foreach (var group in colorSelection.GroupBy(c => c.Phrase))
        {
            var edited = PhraseEdits.SetPhonemeColors(colorOrigin[group.Key], group.Select(c => c.Index), color);
            if (!(edited.PhonemeColors ?? []).SequenceEqual(phrases[group.Key].PhonemeColors ?? []))
            {
                phrases[group.Key] = edited;
                changed = true;
            }
        }
        if (changed)
        {
            Rebuild(rescale: false);
            Notify();
        }
        else
        {
            InvalidateVisual();
        }
    }

    private void SweepColors(Point p)
    {
        if (PhonemeAt(p) is not { } over || over.Phrase != sweepAnchor.Phrase)
        {
            return;
        }
        var (from, to) = (Math.Min(sweepAnchor.Index, over.Index), Math.Max(sweepAnchor.Index, over.Index));
        var layout = views[over.Phrase].Timed.Layout;
        for (var i = from; i <= to; i++)
        {
            if (!layout.Phonemes[i].IsPause)
            {
                colorSelection.Add((over.Phrase, i));
            }
        }
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && colorSelection.Count > 0)
        {
            colorSelection.Clear();
            InvalidateVisual();
            e.Handled = true;
        }
    }

    private void BeginDrag(DragKind kind, (int Phrase, int Index) target, Point p, PointerPressedEventArgs e)
    {
        drag = kind;
        dragPhrase = target.Phrase;
        dragIndex = target.Index;
        dragStartX = p.X;
        dragStartY = p.Y;
        dragOrigin = views[target.Phrase].Timed;
        dragStartOffset = dragOrigin.PitchOffsets is { } offsets && target.Index < offsets.Length ? offsets[target.Index] : 0;
        selected = target;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (drag == DragKind.Boundary && dragOrigin is not null)
        {
            var delta = (p.X - dragStartX) / ppms;
            var edited = dragIndex + 1 < dragOrigin.DurationsMs.Length
                ? PhraseEdits.MoveBoundary(dragOrigin, dragIndex, delta)
                : PhraseEdits.SetDuration(dragOrigin, dragIndex, dragOrigin.DurationsMs[dragIndex] + delta);
            Apply(dragPhrase, edited);
            return;
        }
        if (drag == DragKind.ColorMove)
        {
            MoveColors(p);
            return;
        }
        if (drag == DragKind.ColorSweep)
        {
            SweepColors(p);
            return;
        }
        if (drag == DragKind.Pitch && dragOrigin is not null)
        {
            var semitones = dragStartOffset + (dragStartY - p.Y) * SemitonesPerPixel;
            Apply(dragPhrase, PhraseEdits.SetPitchOffset(dragOrigin, dragIndex, (float)Math.Round(semitones, 1)));
            return;
        }
        if (take is null)
        {
            return;
        }
        var over = p.Y >= RulerHeight + WordsHeight && p.Y < RulerHeight + WordsHeight + PhonemesHeight ? PhonemeAt(p) : null;
        if (over != hover)
        {
            hover = over;
            InvalidateVisual();
        }
        Cursor = new Cursor(p.Y >= RulerHeight + WordsHeight && p.Y < RulerHeight + WordsHeight + PhonemesHeight && BoundaryAt(p) is not null ? StandardCursorType.SizeWestEast
            : p.Y >= PitchTop - 6 && HandleAt(p) is not null ? StandardCursorType.SizeNorthSouth
            : p.Y >= ColorTop && p.Y < ColorTop + ColorHeight && PhonemeAt(p) is not null ? StandardCursorType.SizeNorthSouth : StandardCursorType.Arrow);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (drag != DragKind.None)
        {
            var wasColor = drag is DragKind.ColorMove or DragKind.ColorSweep;
            drag = DragKind.None;
            dragOrigin = null;
            e.Pointer.Capture(null);
            if (!wasColor)
            {
                Rebuild(rescale: true, expandOnly: true);
            }
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (hover is not null)
        {
            hover = null;
            InvalidateVisual();
        }
    }

    /// <summary>Swaps one sentence for an edited one and tells the owner.</summary>
    private void Apply(int phrase, TimedPhrase edited)
    {
        phrases[phrase] = edited;
        Rebuild(rescale: false);
        Notify();
    }

    private void Notify()
    {
        notifying = true;
        try
        {
            Edited?.Invoke([.. phrases]);
        }
        finally
        {
            notifying = false;
        }
    }

    /// <summary>Puts a sentence edited from outside (a phoneme or word text edit) in place.</summary>
    public void Replace(int phrase, TimedPhrase edited)
    {
        phrases[phrase] = edited;
        Rebuild(rescale: true, expandOnly: true);
        Notify();
    }

    public TimedPhrase? Phrase(int index) => index >= 0 && index < phrases.Count ? phrases[index] : null;
}
