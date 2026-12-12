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

    /// <summary>Strip above the words that says which TTS voice read each run of words.</summary>
    private const double EngineRowHeight = 16;

    private const double WordsTop = RulerHeight + EngineRowHeight;
    private const double WordsHeight = 26;
    private const double PhonemesHeight = 32;
    private const double ColorRowPreferred = 18;
    private const double ColorRowMinimum = 12;
    private const double ColorCircleRadius = 4.5;
    private const double PhonemesBottom = WordsTop + WordsHeight + PhonemesHeight;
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
        ColorSplitter,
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
    private ColorEdit? colorEdit;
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
    /// <summary>
    /// The color canvas is a panel at the bottom of the editor, below the pitch, like OpenUtau's expression lane: its top edge is dragged to resize it
    /// (the rows share the height equally) and it can be hidden. It is not drawn when hidden, and the pitch takes its place.
    /// </summary>
    public bool ShowColors
    {
        get => showColors;
        set
        {
            showColors = value;
            InvalidateVisual();
        }
    }

    private bool showColors = true;

    /// <summary>Height of the color canvas in pixels; 0 picks one that fits every option.</summary>
    public double ColorLaneHeight
    {
        get => colorLaneHeight;
        set
        {
            colorLaneHeight = value;
            InvalidateVisual();
        }
    }

    private double colorLaneHeight;

    /// <summary>Raised when the user resized or closed the color canvas.</summary>
    public event Action? ColorLaneChanged;

    private const double CurveLanePreferred = 120;
    private const double CurveLaneMinimum = 60;

    private double ColorHeight => ShowColors && take is not null
        ? LaneCurve is null
            ? Math.Clamp(ColorLaneHeight <= 0 ? ColorOptionCount * ColorRowPreferred + 4 : ColorLaneHeight, ColorOptionCount * ColorRowMinimum + 4, Math.Max(ColorOptionCount * ColorRowMinimum + 4, Bounds.Height * 0.6))
            : Math.Clamp(ColorLaneHeight <= 0 ? CurveLanePreferred : ColorLaneHeight, CurveLaneMinimum, Math.Max(CurveLaneMinimum, Bounds.Height * 0.6))
        : 0;

    /// <summary>The curve the bottom lane edits; null shows the voice colors.</summary>
    public CurveInfo? LaneCurve
    {
        get => laneCurve;
        set
        {
            laneCurve = value;
            curveEdit = null;
            InvalidateVisual();
            ColorLaneChanged?.Invoke();
        }
    }

    private CurveInfo? laneCurve;

    /// <summary>The variance values the last render fed to the acoustic model, per phrase and curve abbreviation; drawn under the user's curve.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, float[]>>? RealCurves { get; set; }
    private CurveStroke? curveEdit;

    /// <summary>One stroke in the curve lane: the left button draws, the right button puts the curve back to its default.</summary>
    private sealed class CurveStroke(bool reset, Point start)
    {
        public bool Reset { get; } = reset;
        public Point Last { get; set; } = start;
        public string? Tip { get; set; }

        /// <summary>With Shift held the stroke stays at the height it had when Shift went down.</summary>
        public bool ShiftWas { get; set; }

        public double FlatY { get; set; }
    }

    /// <summary>The eraser (right button) takes this much off on each side of the pointer, so a click removes a short piece.</summary>
    private double EraserMs => Math.Max(PhraseCurves.GridMs, 6 / ppms);

    private double LaneInnerTop => ColorTop + 4;

    private double LaneInnerHeight => Math.Max(1, ColorHeight - 8);

    private double CurveY(CurveInfo curve, double value) => LaneInnerTop + LaneInnerHeight * (1 - (value - curve.Min) / (curve.Max - curve.Min));

    private float CurveValueAt(CurveInfo curve, double y) => (float)Math.Clamp(curve.Min + (curve.Max - curve.Min) * (1 - (y - LaneInnerTop) / LaneInnerHeight), curve.Min, curve.Max);

    private double ColorTop => Bounds.Height - ColorHeight;

    private double ColorRowHeight => Math.Max(1, (ColorHeight - 4) / ColorOptionCount);

    private static double PitchTop => PhonemesBottom + 6;

    private double PitchHeight => Math.Max(20, Bounds.Height - PitchTop - 6 - (ColorHeight > 0 ? ColorHeight + 6 : 0));

    private double YOf(double midi) => PitchTop + PitchHeight * (pitchMax - midi) / (pitchMax - pitchMin);

    private double MidiOf(double y) => pitchMax - (y - PitchTop) / PitchHeight * (pitchMax - pitchMin);

    private double SemitonesPerPixel => (pitchMax - pitchMin) / Math.Max(1, PitchHeight);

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
            DrawRenderState(context, view, left, right);
            DrawVoiceStrip(context, view, left, right);
            DrawWords(context, view, left, right);
            DrawPhonemes(context, view, left, right);
            DrawColors(context, view, left, right);
            DrawPitch(context, view, left, right);
        }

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

    /// <summary>Which TTS voice reads a language (code of a word; empty for the line's main language), as text; null shows no strip (DiffSinger alone).</summary>
    public Func<int, int, string, string?>? VoiceLabel { get; set; }

    /// <summary>Render state of each phrase: a bar over the phrase at the top of the ruler (green done, accent being rendered, grey waiting).</summary>
    public IReadOnlyList<PhraseState>? PhraseStates
    {
        get => phraseStates;
        set
        {
            phraseStates = value;
            InvalidateVisual();
        }
    }

    private IReadOnlyList<PhraseState>? phraseStates;

    /// <summary>A label of the voice strip was clicked: phrase, language code of the run and the label's rectangle.</summary>
    public event Action<int, int, string, Rect>? VoiceActivated;

    /// <summary>Runs of spoken words of one language with the pixel span of each; pauses do not break a run.</summary>
    private List<(string Lang, double Left, double Right)> VoiceRuns(PhraseView view)
    {
        var runs = new List<(string Lang, double Left, double Right)>();
        var layout = view.Timed.Layout;
        for (var w = 0; w < layout.Words.Count; w++)
        {
            if (layout.Words[w].Kind == DiffTTS.Core.Text.TokenKind.Pause || WordBounds(view, w) is not { } span)
            {
                continue;
            }
            var lang = layout.Words[w].Lang;
            if (runs.Count > 0 && runs[^1].Lang == lang)
            {
                runs[^1] = (lang, runs[^1].Left, span.Right);
            }
            else
            {
                runs.Add((lang, span.Left, span.Right));
            }
        }
        return runs;
    }

    private void DrawRenderState(DrawingContext context, PhraseView view, double left, double right)
    {
        var state = PhraseStates is { } states && view.Index < states.Count ? states[view.Index] : PhraseState.Pending;
        var x0 = Math.Max(left, X(view.StartMs - DsHeadTailMs()));
        var x1 = Math.Min(right, X(view.EndMs + DsHeadTailMs()));
        if (x1 <= x0)
        {
            return;
        }
        var brush = state switch
        {
            PhraseState.Done => new SolidColorBrush(Color.Parse("#4CAF50")),
            PhraseState.Rendering => Brush("Brush.Accent"),
            _ => Brush("Brush.TextDim"),
        };
        context.DrawRectangle(brush, null, new Rect(x0, 0, x1 - x0, 3));
    }

    private void DrawVoiceStrip(DrawingContext context, PhraseView view, double left, double right)
    {
        if (VoiceLabel is null)
        {
            return;
        }
        var runs = VoiceRuns(view);
        for (var run = 0; run < runs.Count; run++)
        {
            var (lang, x0, x1) = runs[run];
            if (x1 < left || x0 > right || VoiceLabel(view.Index, run, lang) is not { } label)
            {
                continue;
            }
            var rect = new Rect(x0 + 0.5, RulerHeight + 1, Math.Max(2, x1 - x0 - 1), EngineRowHeight - 2);
            context.DrawRectangle(Brush("Brush.Bg2"), new Pen(Brush("Brush.Line"), 1), rect, 4, 4);
            DrawClipped(context, label, rect, Brush("Brush.TextDim"), 10);
        }
    }

    private void DrawWords(DrawingContext context, PhraseView view, double left, double right)
    {
        var layout = view.Timed.Layout;
        var top = WordsTop + 2;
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
        var top = WordsTop + WordsHeight + 2;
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

    /// <summary>
    /// Voice color canvas, the way OpenUtau draws an options expression (ExpressionCanvas, UExpressionType.Options): every phoneme has a column of circles
    /// at its start, one per option (the line's own color first, at the bottom, then every voice color). The phoneme's option is a ring, with a dot when it was set
    /// on purpose; the other options are faint rings. The option names sit in boxes at the left.
    /// </summary>
    private void DrawColors(DrawingContext context, PhraseView view, double left, double right)
    {
        var options = ColorOptionCount;
        var top = ColorTop + 2;
        if (ColorHeight <= 0)
        {
            return;
        }
        if (view.Index == 0)
        {
            context.FillRectangle(Brush("Brush.Bg0"), new Rect(0, ColorTop - 6, Bounds.Width, ColorHeight + 6));
            context.DrawLine(new Pen(Brush("Brush.Line"), 1), new Point(0, ColorTop - 3), new Point(Bounds.Width, ColorTop - 3));
            var middle = ViewX + ViewportWidth / 2;
            context.DrawRectangle(Brush("Brush.TextDim"), null, new Rect(middle - 16, ColorTop - 5, 32, 3), 1.5, 1.5);
            context.DrawText(Text("\u00d7", 14, Brush("Brush.TextDim")), new Point(CloseBox.X + 3, CloseBox.Y - 1));
            for (var i = 0; i < (LaneCurve is null ? options : 0); i++)
            {
                var label = Text(ColorOptionLabel(i), 12, Brush("Brush.Text"));
                var y = Math.Round(OptionY(i) - label.Height / 2);
                context.DrawRectangle(Brush("Brush.Bg1"), new Pen(Brush("Brush.Line"), 1), new Rect(ViewX + 8, y - 0.5, label.Width + 8, label.Height + 2), 4, 4);
                context.DrawText(label, new Point(ViewX + 12, y));
            }
        }
        if (LaneCurve is { } curve)
        {
            DrawCurveLane(context, view, curve, left, right);
            return;
        }
        var faint = new Pen(Brush("Brush.Line"), 1);
        var ring = new Pen(Brush("Brush.TextDim"), 1);
        var layout = view.Timed.Layout;
        for (var j = 1; j < layout.Phonemes.Count; j++)
        {
            var x0 = X(view.Begin[j]);
            if (layout.Phonemes[j].IsPause || x0 < left || x0 > right)
            {
                continue;
            }
            context.DrawLine(faint, new Point(Math.Round(x0) + 0.5, top), new Point(Math.Round(x0) + 0.5, top + options * ColorRowHeight));
            var key = view.Timed.ColorOf(j);
            var chosen = OptionOf(key);
            var isSet = view.Timed.ColorIsSet(j);
            for (var i = 0; i < options; i++)
            {
                var center = new Point(x0 + 4.5, OptionY(i));
                if (i != chosen)
                {
                    context.DrawEllipse(null, ring, center, ColorCircleRadius, ColorCircleRadius);
                    continue;
                }
                if (isSet)
                {
                    context.DrawEllipse(key is null ? Brush("Brush.Accent") : ColorBrush(key), null, center, 2.5, 2.5);
                }
                context.DrawEllipse(null, new Pen(Brush("Brush.Accent"), 3), center, ColorCircleRadius, ColorCircleRadius);
            }
        }
        if (colorEdit is { Tip: { } tip } && view.Index == 0)
        {
            var text = Text(tip, 12, Brush("Brush.Text"));
            var at = new Point(Math.Min(colorEdit.Last.X + 14, Bounds.Width - text.Width - 12), Math.Max(top, colorEdit.Last.Y - text.Height - 8));
            context.DrawRectangle(Brush("Brush.Bg2"), new Pen(Brush("Brush.Accent"), 1), new Rect(at.X - 4, at.Y - 1, text.Width + 8, text.Height + 2), 4, 4);
            context.DrawText(text, at);
        }
    }

    private void DrawCurveLane(DrawingContext context, PhraseView view, CurveInfo curve, double left, double right)
    {
        var from = Math.Max(left, X(view.StartMs));
        var to = Math.Min(right, X(view.EndMs));
        if (view.Index == 0)
        {
            var name = Text($"{Strings.Get("Curve." + curve.Abbr)}  {curve.Min:0}..{curve.Max:0}", 12, Brush("Brush.Text"));
            context.DrawRectangle(Brush("Brush.Bg1"), new Pen(Brush("Brush.Line"), 1), new Rect(ViewX + 8, LaneInnerTop - 0.5, name.Width + 8, name.Height + 2), 4, 4);
            context.DrawText(name, new Point(ViewX + 12, LaneInnerTop));
        }
        var baseline = CurveY(curve, curve.Default);
        if (to > from)
        {
            context.DrawLine(new Pen(Brush("Brush.Line"), 1, dashStyle: DashStyle.Dash), new Point(from, baseline), new Point(to, baseline));
        }
        if (take is not null && RealCurves is { } real && view.Index < real.Count && real[view.Index].TryGetValue(curve.Abbr, out var frames))
        {
            var pen = new Pen(Brush("Brush.TextDim"), 1.5);
            Point? previous = null;
            for (var f = 0; f < frames.Length; f++)
            {
                if (PhraseCurves.RealPosition(curve.Abbr, frames[f]) is not { } position)
                {
                    break;
                }
                var point = new Point(X(view.StartMs + (f - DiffTTS.Core.DiffSinger.DsPhrase.HeadFrames) * take.FrameMs), LaneInnerTop + LaneInnerHeight * (1 - position));
                if (previous is { } last && point.X >= left && last.X <= to)
                {
                    context.DrawLine(pen, last, point);
                }
                previous = point;
            }
        }
        var points = PhraseCurves.Points(view.Timed, curve.Abbr);
        if (points.Count > 0)
        {
            var path = points.Select(p => new Point(X(view.StartMs + p.Ms), CurveY(curve, p.Value))).ToList();
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(path[0].X, baseline), true);
                foreach (var point in path)
                {
                    g.LineTo(point);
                }
                g.LineTo(new Point(path[^1].X, baseline));
                g.EndFigure(true);
            }
            var accent = Brush("Brush.Accent");
            context.DrawGeometry(accent is ISolidColorBrush solid ? new SolidColorBrush(solid.Color, 0.2) : accent, null, geometry);
            var pen = new Pen(accent, 2);
            for (var i = 1; i < path.Count; i++)
            {
                context.DrawLine(pen, path[i - 1], path[i]);
            }
            if (path.Count == 1)
            {
                context.DrawEllipse(accent, null, path[0], 3, 3);
            }
        }
        if (curveEdit is { Tip: { } tip } && view.Index == 0)
        {
            var text = Text(tip, 12, Brush("Brush.Text"));
            var at = new Point(Math.Min(curveEdit.Last.X + 14, Bounds.Width - text.Width - 12), Math.Max(LaneInnerTop, curveEdit.Last.Y - text.Height - 8));
            context.DrawRectangle(Brush("Brush.Bg2"), new Pen(Brush("Brush.Accent"), 1), new Rect(at.X - 4, at.Y - 1, text.Width + 8, text.Height + 2), 4, 4);
            context.DrawText(text, at);
        }
    }

    /// <summary>A stroke over the curve lane: every phrase the pointer passed between its last and current position gets the straight stretch drawn (or cleared).</summary>
    private void UpdateCurve(Point p, bool shift = false)
    {
        if (curveEdit is not { } edit || LaneCurve is not { } curve)
        {
            return;
        }
        if (shift && !edit.Reset)
        {
            if (!edit.ShiftWas)
            {
                edit.FlatY = edit.Last.Y;
            }
            p = new Point(p.X, edit.FlatY);
        }
        edit.ShiftWas = shift;
        var (a, b) = edit.Last.X <= p.X ? (edit.Last, p) : (p, edit.Last);
        var changed = false;
        foreach (var view in views.ToList())
        {
            var lo = Math.Max(a.X, X(view.StartMs));
            var hi = Math.Min(b.X, X(view.EndMs));
            if (lo > hi)
            {
                continue;
            }
            double YAt(double x) => Math.Abs(b.X - a.X) < 1e-6 ? b.Y : a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
            var timed = phrases[view.Index];
            var edited = edit.Reset
                ? PhraseEdits.EraseCurve(timed, curve, lo / ppms - view.StartMs - EraserMs, hi / ppms - view.StartMs + EraserMs)
                : PhraseEdits.DrawCurve(timed, curve, lo / ppms - view.StartMs, CurveValueAt(curve, YAt(lo)), hi / ppms - view.StartMs, CurveValueAt(curve, YAt(hi)));
            if (!ReferenceEquals(edited, timed))
            {
                phrases[view.Index] = edited;
                changed = true;
            }
        }
        edit.Tip = edit.Reset ? Strings.Get("Editor.CurveReset") : $"{CurveValueAt(curve, p.Y):0}";
        edit.Last = p;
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

    private double ViewportWidth => (Parent as Control)?.Bounds.Width ?? Bounds.Width;

    /// <summary>The close button of the color canvas, at its top right corner.</summary>
    private Rect CloseBox => new(ViewX + ViewportWidth - 22, ColorTop + 3, 16, 16);

    /// <summary>The strip above the canvas that resizes it.</summary>
    private bool OnColorSplitter(Point p) => ColorHeight > 0 && p.Y >= ColorTop - 8 && p.Y < ColorTop;

    /// <summary>The line's own color and the voice colors; option 0 is the line's.</summary>
    private int ColorOptionCount => 1 + VoiceColors.Count;

    private string ColorOptionLabel(int option) => option == 0 ? Strings.Get("Editor.LineColor") : VoiceColors[option - 1].Label;

    private string? ColorKeyOf(int option) => option <= 0 || option > VoiceColors.Count ? null : VoiceColors[option - 1].Key;

    private int OptionOf(string? key)
    {
        var index = key is null ? -1 : VoiceColors.ToList().FindIndex(c => c.Key == key);
        return index + 1;
    }

    /// <summary>Options are stacked from the bottom: option 0 is the lowest row.</summary>
    private double OptionY(int option) => ColorTop + 2 + (ColorOptionCount - 1 - option + 0.5) * ColorRowHeight;

    /// <summary>The option under a y, like OpenUtau: the lane is cut into equal rows.</summary>
    private int OptionAt(double y) => Math.Clamp((int)Math.Floor((1 - (y - ColorTop - 2) / (ColorOptionCount * ColorRowHeight)) * ColorOptionCount), 0, ColorOptionCount - 1);

    /// <summary>State of one stroke in the color canvas (OpenUtau's ExpSetValueState and ExpResetValueState).</summary>
    private sealed class ColorEdit(bool reset, bool shift, Point start)
    {
        public bool Reset { get; } = reset;
        public bool Shift { get; set; } = shift;
        public bool ShiftWas { get; set; }
        public int StartOption { get; set; }
        public Point Last { get; set; } = start;
        public string? Tip { get; set; }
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
        return new Rect(X(view.Begin[j]), WordsTop + WordsHeight + 2, Math.Max(2, X(view.Timed.DurationsMs[j])), PhonemesHeight - 4);
    }

    private Rect WordRect(int phrase, int word)
    {
        var view = views[phrase];
        var layout = view.Timed.Layout;
        var indexes = Enumerable.Range(1, layout.Phonemes.Count - 1).Where(i => layout.Phonemes[i].WordIndex == word).ToList();
        var x0 = X(view.Begin[indexes[0]]);
        return new Rect(x0, WordsTop + 2, Math.Max(2, X(view.Begin[indexes[^1]] + view.Timed.DurationsMs[indexes[^1]]) - x0), WordsHeight - 4);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var buttons = e.GetCurrentPoint(this).Properties;
        if (take is null || !(buttons.IsLeftButtonPressed || buttons.IsRightButtonPressed))
        {
            return;
        }
        Focus();
        var p = e.GetPosition(this);
        if (ColorHeight > 0 && buttons.IsLeftButtonPressed && CloseBox.Contains(p))
        {
            ShowColors = false;
            ColorLaneChanged?.Invoke();
            return;
        }
        if (buttons.IsLeftButtonPressed && OnColorSplitter(p))
        {
            drag = DragKind.ColorSplitter;
            e.Pointer.Capture(this);
            return;
        }
        if (ColorHeight > 0 && p.Y >= ColorTop && p.Y < ColorTop + ColorHeight && LaneCurve is not null)
        {
            curveEdit = new CurveStroke(buttons.IsRightButtonPressed, p);
            e.Pointer.Capture(this);
            UpdateCurve(p, e.KeyModifiers == KeyModifiers.Shift);
            return;
        }
        if (ColorHeight > 0 && p.Y >= ColorTop && p.Y < ColorTop + ColorHeight)
        {
            colorEdit = new ColorEdit(buttons.IsRightButtonPressed, e.KeyModifiers == KeyModifiers.Shift, p);
            e.Pointer.Capture(this);
            UpdateColors(p, colorEdit.Shift);
            return;
        }
        if (!buttons.IsLeftButtonPressed)
        {
            return;
        }
        if (p.Y < RulerHeight)
        {
            CursorMs = Math.Max(0, p.X / ppms);
            CursorRequested?.Invoke(CursorMs / 1000);
            InvalidateVisual();
            return;
        }
        if (p.Y < WordsTop)
        {
            foreach (var view in views)
            {
                var runs = VoiceRuns(view);
                for (var run = 0; run < runs.Count; run++)
                {
                    var (lang, x0, x1) = runs[run];
                    if (VoiceLabel?.Invoke(view.Index, run, lang) is not null && p.X >= x0 && p.X <= x1)
                    {
                        VoiceActivated?.Invoke(view.Index, run, lang, new Rect(x0, RulerHeight, x1 - x0, EngineRowHeight));
                        return;
                    }
                }
            }
            return;
        }
        if (p.Y < WordsTop + WordsHeight)
        {
            if (e.ClickCount == 2 && WordAt(p) is { } word)
            {
                WordActivated?.Invoke(word.Phrase, word.Word, WordRect(word.Phrase, word.Word));
            }
            return;
        }
        if (p.Y < WordsTop + WordsHeight + PhonemesHeight)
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

    /// <summary>
    /// A stroke over the color canvas. Every phoneme between the last and the current pointer position takes the option at the pointer's height there;
    /// with Shift held the option under the pointer when Shift went down is kept, so a horizontal drag paints one color over many phonemes.
    /// The right button puts the phonemes back to the default.
    /// </summary>
    private void UpdateColors(Point p, bool shift)
    {
        if (colorEdit is not { } edit)
        {
            return;
        }
        edit.Shift = shift;
        if (edit.Shift != edit.ShiftWas)
        {
            edit.StartOption = OptionAt(p.Y);
        }
        var (a, b) = edit.Last.X <= p.X ? (edit.Last, p) : (p, edit.Last);
        var changed = false;
        foreach (var view in views)
        {
            var edited = view.Timed;
            for (var j = 1; j < view.Timed.Layout.Phonemes.Count; j++)
            {
                if (view.Timed.Layout.Phonemes[j].IsPause || X(view.Begin[j] + view.Timed.DurationsMs[j]) < a.X || X(view.Begin[j]) > b.X)
                {
                    continue;
                }
                var y = Math.Abs(b.X - a.X) < 1e-6 ? b.Y : a.Y + (b.Y - a.Y) * (X(view.Begin[j]) - a.X) / (b.X - a.X);
                var option = edit.Shift ? edit.StartOption : OptionAt(y);
                edited = edit.Reset ? PhraseEdits.ResetPhonemeColors(edited, [j]) : PhraseEdits.SetPhonemeColors(edited, [j], ColorKeyOf(option));
            }
            if (!(edited.PhonemeColors ?? []).SequenceEqual(view.Timed.PhonemeColors ?? []))
            {
                phrases[view.Index] = edited;
                changed = true;
            }
        }
        edit.Tip = edit.Reset ? ColorOptionLabel(0) : ColorOptionLabel(edit.Shift ? edit.StartOption : OptionAt(p.Y));
        edit.ShiftWas = edit.Shift;
        edit.Last = p;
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

    private Point lastPointer;

    /// <summary>The phoneme the S key splits: the one under the pointer, cut where the pointer is, else the selected one, cut in the middle.</summary>
    public (int Phrase, int Index, double Fraction)? SplitTarget()
    {
        if (take is null)
        {
            return null;
        }
        var target = hover ?? selected;
        if (target is not { } t || t.Phrase >= views.Count || t.Index < 1 || t.Index >= views[t.Phrase].Timed.Layout.Phonemes.Count || views[t.Phrase].Timed.Layout.Phonemes[t.Index].IsPause)
        {
            return null;
        }
        var view = views[t.Phrase];
        var width = X(view.Timed.DurationsMs[t.Index]);
        var fraction = hover == target && width > 0 ? Math.Clamp((lastPointer.X - X(view.Begin[t.Index])) / width, 0, 1) : 0.5;
        return (t.Phrase, t.Index, fraction);
    }

    /// <summary>Opens the phoneme text box over a phoneme, as a double click does.</summary>
    public void ActivatePhoneme(int phrase, int index)
    {
        if (phrase < views.Count && index < views[phrase].Timed.Layout.Phonemes.Count)
        {
            selected = (phrase, index);
            PhonemeActivated?.Invoke(phrase, index, PhonemeRect(phrase, index));
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        lastPointer = p;
        if (drag == DragKind.Boundary && dragOrigin is not null)
        {
            var delta = (p.X - dragStartX) / ppms;
            var edited = dragIndex + 1 < dragOrigin.DurationsMs.Length
                ? PhraseEdits.MoveBoundary(dragOrigin, dragIndex, delta)
                : PhraseEdits.SetDuration(dragOrigin, dragIndex, dragOrigin.DurationsMs[dragIndex] + delta);
            Apply(dragPhrase, edited);
            return;
        }
        if (drag == DragKind.ColorSplitter)
        {
            ColorLaneHeight = Bounds.Height - p.Y;
            return;
        }
        if (curveEdit is not null)
        {
            UpdateCurve(p, e.KeyModifiers == KeyModifiers.Shift);
            return;
        }
        if (colorEdit is not null)
        {
            UpdateColors(p, e.KeyModifiers == KeyModifiers.Shift);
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
        var over = p.Y >= WordsTop + WordsHeight && p.Y < WordsTop + WordsHeight + PhonemesHeight ? PhonemeAt(p) : null;
        if (over != hover)
        {
            hover = over;
            InvalidateVisual();
        }
        Cursor = new Cursor(p.Y >= WordsTop + WordsHeight && p.Y < WordsTop + WordsHeight + PhonemesHeight && BoundaryAt(p) is not null ? StandardCursorType.SizeWestEast
            : p.Y >= PitchTop - 6 && HandleAt(p) is not null ? StandardCursorType.SizeNorthSouth
            : OnColorSplitter(p) ? StandardCursorType.SizeNorthSouth
            : ColorHeight > 0 && CloseBox.Contains(p) ? StandardCursorType.Hand
            : ColorHeight > 0 && p.Y >= ColorTop && p.Y < ColorTop + ColorHeight && LaneCurve is not null ? StandardCursorType.Cross
            : ColorHeight > 0 && p.Y >= ColorTop && p.Y < ColorTop + ColorHeight && PhonemeAt(p) is not null ? StandardCursorType.Hand : StandardCursorType.Arrow);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (curveEdit is not null)
        {
            curveEdit = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            return;
        }
        if (colorEdit is not null)
        {
            colorEdit = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            return;
        }
        if (drag == DragKind.ColorSplitter)
        {
            drag = DragKind.None;
            e.Pointer.Capture(null);
            ColorLaneChanged?.Invoke();
            return;
        }
        if (drag != DragKind.None)
        {
            drag = DragKind.None;
            dragOrigin = null;
            e.Pointer.Capture(null);
            Rebuild(rescale: true, expandOnly: true);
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
