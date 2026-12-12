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
        var spans = new List<(int BeginTick, int EndTick, int Tone)>();
        for (var i = 1; i < layout.Phonemes.Count; i++)
        {
            if (layout.Phonemes[i].IsPause || phrase.DurationsMs[i] <= 0 || curve.Length == 0)
            {
                continue;
            }
            var (begin, end) = (starts[i], starts[i + 1]);
            var samples = Enumerable.Range(0, 5).Select(k => MidiAt(begin + (end - begin) * (k + 0.5) / 5)).Order().ToArray();
            var tone = (int)Math.Round(samples[2]);
            spans.Add((Ticks(offsetMs + begin), Ticks(offsetMs + begin) + Math.Max(1, Ticks(end - begin)), tone));
            notes.Add(new Dictionary<string, object>
            {
                ["position"] = Ticks(offsetMs + begin),
                ["duration"] = Math.Max(1, Ticks(end - begin)),
                ["tone"] = tone,
                ["lyric"] = "[" + layout.Phonemes[i].Symbol + "]",
                ["pitch"] = new Dictionary<string, object>
                {
                    ["data"] = new List<object>
                    {
                        new Dictionary<string, object> { ["x"] = -1, ["y"] = 0, ["shape"] = "l" },
                        new Dictionary<string, object> { ["x"] = 0, ["y"] = 0, ["shape"] = "l" },
                    },
                    ["snap_first"] = true,
                },
                ["vibrato"] = new Dictionary<string, object> { ["length"] = 0, ["period"] = 175, ["depth"] = 25, ["in"] = 10, ["out"] = 10, ["shift"] = 0, ["drift"] = 0, ["vol_link"] = 0 },
                ["tuning"] = 0,
                ["phoneme_expressions"] = colors.Length > 1 && colorIndex >= 0
                    ? new List<object> { new Dictionary<string, object> { ["index"] = 0, ["abbr"] = "clr", ["value"] = colorIndex } }
                    : new List<object>(),
                ["phoneme_overrides"] = new List<object>(),
            });
        }
        // The base pitch steps from one tone to the next over the millisecond before a note, so the curve gets a point on both sides of every boundary.
        var pitd = new List<(int X, int Y)>();
        foreach (var (beginTick, endTick, tone) in spans)
        {
            var ticks = new SortedSet<int> { beginTick, endTick - 1 };
            for (var tick = (beginTick / PitdStepTicks + 1) * PitdStepTicks; tick < endTick - 1; tick += PitdStepTicks)
            {
                ticks.Add(tick);
            }
            foreach (var tick in ticks)
            {
                var ms = tick * 60000.0 / (480 * Bpm) - offsetMs;
                pitd.Add((tick, (int)Math.Round((MidiAt(ms) - tone) * 100)));
            }
        }
        return (notes, pitd, starts[^1]);
    }

    /// <summary>480 ticks per beat.</summary>
    private static int Ticks(double ms) => (int)Math.Round(ms * 480 * Bpm / 60000);
}
