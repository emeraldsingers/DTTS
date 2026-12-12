using System.Globalization;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DiffTTS.Core.Editing;

/// <summary>One script line for export: its phrases with final timings and tones, and the voice that sings it.</summary>
/// <param name="SingerDir">Folder with the voice's acoustic dsconfig.yaml.</param>
/// <param name="Color">Subbank color name of the line's voice color, or null.</param>
/// <param name="Phonemizer">Language profile name, e.g. DiffSingerRussianPhonemizer.</param>
/// <param name="Pitch">Pitch settings the line is rendered with (center already includes the line's pitch shift); the pitch curve is written as PITD.</param>
/// <param name="FrameMs">Frame length of the acoustic model.</param>
/// <param name="PhraseGapMs">Silence between the sentences of the line.</param>
public sealed record UstxLine(string SingerDir, IReadOnlyList<Subbank> Subbanks, string? Color, string Phonemizer, string Text, IReadOnlyList<TimedPhrase> Phrases, double PauseAfterMs, PitchSettings Pitch, double FrameMs, double PhraseGapMs = 0);

/// <summary>
/// Writes a script as an OpenUtau project (ustx 0.10, YAML). The tempo is 125 bpm, so one tick (480 per beat) is one millisecond.
/// Every phoneme becomes its own note whose lyric is the phoneme as a phonetic hint ("[ru/a]"); pauses are rests.
/// The pitch of the phrase is written as a PITD curve (cents) against the note tones, and the notes have no portamento, so the base pitch is a plain step.
/// </summary>
public static class UstxExport
{
    public const double Bpm = 125;
    public const string UstxVersion = "0.10";
    private const int PitdStepTicks = 5;
    private const int PitdLimitCents = 1200;
    private const string PhonemizerNamespace = "OpenUtau.Core.DiffSinger.";

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .DisableAliases()
        .Build();

    /// <summary>The singer id OpenUtau knows a bank by: the path below its Singers folder.</summary>
    public static string SingerId(string singerDir, char separator = '\\')
    {
        var parts = Path.GetFullPath(singerDir).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var root = Array.FindIndex(parts, p => p.Equals("Singers", StringComparison.OrdinalIgnoreCase));
        var id = root >= 0 && root < parts.Length - 1 ? parts[(root + 1)..] : parts[^1..];
        return string.Join(separator, id);
    }

    public static string Build(IReadOnlyList<UstxLine> lines, string projectName, char separator = '\\')
    {
        var trackIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var tracks = new List<object>();
        var parts = new List<object>();
        var cursorMs = 0.0;
        foreach (var line in lines)
        {
            var singer = SingerId(line.SingerDir, separator);
            var key = singer + "|" + line.Phonemizer;
            if (!trackIndex.TryGetValue(key, out var trackNo))
            {
                trackNo = tracks.Count;
                trackIndex[key] = trackNo;
                tracks.Add(Track(line, singer, trackNo));
            }
            var notes = new List<object>();
            var pitd = new List<(int X, int Y)>();
            var lineMs = 0.0;
            foreach (var phrase in line.Phrases)
            {
                var (phraseNotes, phrasePitd, phraseMs) = Notes(phrase, lineMs, line);
                notes.AddRange(phraseNotes);
                pitd.AddRange(phrasePitd);
                lineMs += phraseMs + line.PhraseGapMs;
            }
            lineMs = Math.Max(0, lineMs - line.PhraseGapMs);
            var duration = Ticks(lineMs);
            var curves = new List<object>();
            if (pitd.Count > 0)
            {
                curves.Add(new Dictionary<string, object> { ["xs"] = pitd.Select(p => p.X).ToList(), ["ys"] = pitd.Select(p => p.Y).ToList(), ["abbr"] = "pitd" });
            }
            parts.Add(new Dictionary<string, object>
            {
                ["name"] = line.Text.Length > 40 ? line.Text[..40] : line.Text,
                ["comment"] = "",
                ["track_no"] = trackNo,
                ["position"] = Ticks(cursorMs),
                ["duration"] = duration,
                ["notes"] = notes,
                ["curves"] = curves,
            });
            cursorMs += lineMs + line.PauseAfterMs;
        }
        var project = new Dictionary<string, object>
        {
            ["name"] = projectName,
            ["comment"] = "",
            ["output_dir"] = "Vocal",
            ["cache_dir"] = "UCache",
            ["ustx_version"] = UstxVersion,
            ["key"] = 0,
            ["time_signatures"] = new List<object> { new Dictionary<string, object> { ["bar_position"] = 0, ["beat_per_bar"] = 4, ["beat_unit"] = 4 } },
            ["tempos"] = new List<object> { new Dictionary<string, object> { ["position"] = 0, ["bpm"] = Bpm } },
            ["tracks"] = tracks,
            ["voice_parts"] = parts,
            ["wave_parts"] = new List<object>(),
        };
        return Serializer.Serialize(project);
    }

    public static void Save(string path, IReadOnlyList<UstxLine> lines, char separator = '\\') =>
        File.WriteAllText(path, Build(lines, Path.GetFileNameWithoutExtension(path), separator), new System.Text.UTF8Encoding(false));

    private static Dictionary<string, object> Track(UstxLine line, string singer, int trackNo) => new()
    {
        ["singer"] = singer,
        ["phonemizer"] = PhonemizerNamespace + line.Phonemizer,
        ["renderer_settings"] = new Dictionary<string, object> { ["renderer"] = "DIFFSINGER" },
        ["track_name"] = "Track" + (trackNo + 1).ToString(CultureInfo.InvariantCulture),
        ["track_color"] = "Blue",
        ["mute"] = false,
        ["solo"] = false,
        ["volume"] = 0,
        ["pan"] = 0,
        ["track_expressions"] = new List<object>(),
        ["voice_color_names"] = ColorNames(line.Subbanks) is { Length: > 0 } names ? names : [""],
    };

    /// <summary>Index of the phoneme's voice color among the singer's colors: its own or its word's (stored as the speaker name), else the line's.</summary>
    private static int PhonemeColorIndex(TimedPhrase phrase, int phoneme, UstxLine line, string[] colors, int lineColorIndex)
    {
        if (phrase.ColorOf(phoneme) is { } speaker)
        {
            var bank = line.Subbanks.FirstOrDefault(b => string.Equals(b.Suffix.Replace('\\', '/').Split('/')[^1], speaker, StringComparison.OrdinalIgnoreCase));
            if (bank is not null)
            {
                return Array.IndexOf(colors, bank.Color);
            }
        }
        return lineColorIndex;
    }

    private static string[] ColorNames(IReadOnlyList<Subbank> subbanks) => [.. subbanks.Select(s => s.Color).Distinct().Order(StringComparer.CurrentCulture)];

    /// <summary>Notes and PITD points of one phrase placed <paramref name="offsetMs"/> into the line (points are in ticks of the part); also the phrase length in ms.</summary>
    private static (List<object> Notes, List<(int X, int Y)> Pitd, double Ms) Notes(TimedPhrase phrase, double offsetMs, UstxLine line)
    {
        var layout = phrase.Layout;
        var starts = new double[layout.Phonemes.Count + 1];
        for (var i = 0; i < layout.Phonemes.Count; i++)
        {
            starts[i + 1] = starts[i] + phrase.DurationsMs[i];
        }
        var curve = PhraseRenderer.PreviewPitch(phrase, line.Pitch, line.FrameMs);
        float MidiAt(double ms)
        {
            var x = Math.Clamp(ms / line.FrameMs - 0.5, 0, curve.Length - 1);
            var a = (int)Math.Floor(x);
            var b = Math.Min(a + 1, curve.Length - 1);
            return (float)(curve[a] + (curve[b] - curve[a]) * (x - a));
        }
        var colors = ColorNames(line.Subbanks);
        var colorIndex = line.Color is null ? -1 : Array.IndexOf(colors, line.Color);
        var notes = new List<object>();
        var pitd = new List<(int X, int Y)>();
        if (curve.Length == 0)
        {
            return (notes, pitd, starts[^1]);
        }
        // Every note gets the tone the contour has over it, so the notes follow the melody and PITD only holds what is left.
        var phraseTone = (int)Math.Round(curve.Order().ElementAt(curve.Length / 2));
        var tones = PhonemeTones(phrase, starts, MidiAt, phraseTone);
        var spans = new List<(int Start, int End, int Tone)>();
        var bounds = starts.Select(ms => Ticks(offsetMs + ms)).ToArray();
        for (var i = 1; i < layout.Phonemes.Count; i++)
        {
            // Durations come from neighbouring rounded boundaries, so notes never overlap.
            var duration = bounds[i + 1] - bounds[i];
            if (layout.Phonemes[i].IsPause || duration < 1)
            {
                continue;
            }
            spans.Add((bounds[i], bounds[i] + duration, tones[i]));
            notes.Add(new Dictionary<string, object>
            {
                ["position"] = bounds[i],
                ["duration"] = duration,
                ["tone"] = tones[i],
                ["lyric"] = "[" + layout.Phonemes[i].Symbol + "]",
                ["pitch"] = new Dictionary<string, object>
                {
                    ["data"] = new List<object>
                    {
                        new Dictionary<string, object> { ["x"] = -25, ["y"] = 0, ["shape"] = "io" },
                        new Dictionary<string, object> { ["x"] = 25, ["y"] = 0, ["shape"] = "io" },
                    },
                    ["snap_first"] = true,
                },
                ["vibrato"] = new Dictionary<string, object> { ["length"] = 0, ["period"] = 175, ["depth"] = 25, ["in"] = 10, ["out"] = 10, ["shift"] = 0, ["drift"] = 0, ["vol_link"] = 0 },
                ["tuning"] = 0,
                ["phoneme_expressions"] = colors.Length > 1 && PhonemeColorIndex(phrase, i, line, colors, colorIndex) is >= 0 and var index
                    ? new List<object> { new Dictionary<string, object> { ["index"] = 0, ["abbr"] = "clr", ["value"] = index } }
                    : new List<object>(),
                ["phoneme_overrides"] = new List<object>(),
            });
        }
        if (notes.Count > 0)
        {
            var from = bounds[1] / PitdStepTicks * PitdStepTicks;
            for (var tick = from; tick <= bounds[^1]; tick += PitdStepTicks)
            {
                var ms = Math.Max(0, tick * 60000.0 / (480 * Bpm) - offsetMs);
                // The contour minus the base pitch OpenUtau makes from these notes, glides between tones included, so base + PITD is the contour everywhere.
                pitd.Add((tick, Math.Clamp((int)Math.Round(MidiAt(ms) * 100 - BaseCents(spans, tick)), -PitdLimitCents, PitdLimitCents)));
            }
        }
        return (notes, pitd, starts[^1]);
    }

    /// <summary>
    /// The note tone of every layout phoneme: the median of the pitch contour over the phoneme itself, rounded. A consonant takes the pitch that is under it (it often already moves
    /// toward the next vowel), not its vowel group's, so what is left for PITD stays small.
    /// </summary>
    private static int[] PhonemeTones(TimedPhrase phrase, double[] starts, Func<double, float> midiAt, int fallback)
    {
        var tones = new int[phrase.Layout.Phonemes.Count];
        Array.Fill(tones, fallback);
        for (var i = 1; i < tones.Length; i++)
        {
            var samples = new List<float>();
            for (var ms = starts[i]; ms < starts[i + 1]; ms += 5)
            {
                samples.Add(midiAt(ms));
            }
            if (samples.Count == 0)
            {
                samples.Add(midiAt((starts[i] + starts[i + 1]) / 2));
            }
            samples.Sort();
            tones[i] = (int)Math.Round(samples[samples.Count / 2]);
        }
        return tones;
    }

    /// <summary>Half the width of OpenUtau's default portamento between adjacent notes, in ticks (the pitch points at x = -25 and +25 ms).</summary>
    private const int GlideTicks = 25;

    /// <summary>
    /// The base pitch (cents) OpenUtau makes at a tick from notes that carry the default pitch points ("io" shape, first point snapped to the previous tone): the tone of the note
    /// the tick is in, with a half-cosine glide from the previous tone over [start - 25, start + 25) ticks when the notes touch. Ported from OpenUtau RenderPhrase (flat steps,
    /// then each note's pitch points added as point - basePitch) and MusicMath.SinEasingInOut.
    /// </summary>
    public static double BaseCents(IReadOnlyList<(int Start, int End, int Tone)> notes, int tick)
    {
        if (notes.Count == 0)
        {
            return 0;
        }
        // Flat steps: a gap takes the tone of the note after it.
        var flat = notes[^1].Tone;
        for (var k = 0; k < notes.Count; k++)
        {
            if (tick < notes[k].End)
            {
                flat = notes[k].Tone;
                break;
            }
        }
        double total = flat * 100;
        for (var j = 0; j < notes.Count; j++)
        {
            var note = notes[j];
            if (tick < note.Start - GlideTicks || tick >= note.Start + GlideTicks)
            {
                continue;
            }
            var hasPrev = j > 0;
            var touching = hasPrev && notes[j - 1].End == note.Start;
            var from = (touching ? notes[j - 1].Tone : note.Tone) * 100.0;
            var to = note.Tone * 100.0;
            var glide = from + (to - from) * (1 - Math.Cos((tick - (note.Start - GlideTicks)) / (2.0 * GlideTicks) * Math.PI)) / 2;
            var basePitch = hasPrev && tick < notes[j - 1].End ? notes[j - 1].Tone * 100.0 : to;
            total += glide - basePitch;
        }
        return total;
    }

    /// <summary>480 ticks per beat.</summary>
    private static int Ticks(double ms) => (int)Math.Round(ms * 480 * Bpm / 60000);
}
