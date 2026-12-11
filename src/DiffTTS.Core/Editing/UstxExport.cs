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
public sealed record UstxLine(string SingerDir, IReadOnlyList<Subbank> Subbanks, string? Color, string Phonemizer, string Text, IReadOnlyList<TimedPhrase> Phrases, double PauseAfterMs);

/// <summary>
/// Writes a script as an OpenUtau project (ustx 0.10, YAML). The tempo is 125 bpm, so one tick (480 per beat) is one millisecond.
/// Each DiffSinger group (vowel onset to the next) becomes a note whose lyric is the group's phonemes as a phonetic hint.
/// </summary>
public static class UstxExport
{
    public const double Bpm = 125;
    public const string UstxVersion = "0.10";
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
            var lineMs = 0.0;
            foreach (var phrase in line.Phrases)
            {
                var (phraseNotes, phraseMs) = Notes(phrase, lineMs, line);
                notes.AddRange(phraseNotes);
                lineMs += phraseMs;
            }
            var duration = Ticks(lineMs);
            parts.Add(new Dictionary<string, object>
            {
                ["name"] = line.Text.Length > 40 ? line.Text[..40] : line.Text,
                ["comment"] = "",
                ["track_no"] = trackNo,
                ["position"] = Ticks(cursorMs),
                ["duration"] = duration,
                ["notes"] = notes,
                ["curves"] = new List<object>(),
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

    /// <summary>Notes of one phrase from the phrase start; also the phrase length in ms.</summary>
    private static (List<object> Notes, double Ms) Notes(TimedPhrase phrase, double offsetMs, UstxLine line)
    {
        var layout = phrase.Layout;
        var starts = new double[layout.Phonemes.Count + 1];
        for (var i = 0; i < layout.Phonemes.Count; i++)
        {
            starts[i + 1] = starts[i] + phrase.DurationsMs[i];
        }
        var colors = ColorNames(line.Subbanks);
        var colorIndex = line.Color is null ? -1 : Array.IndexOf(colors, line.Color);
        var notes = new List<object>();
        var leading = new List<int>();
        for (var g = 0; g < layout.Groups.Count; g++)
        {
            var indexes = layout.Groups[g].PhonemeIndexes;
            var first = layout.Phonemes[indexes[0]];
            if (first.IsPause)
            {
                // Consonants after a pause belong to the next vowel; the pause itself is a rest.
                leading = [.. indexes.Skip(1)];
                continue;
            }
            var span = leading.Concat(indexes).ToList();
            leading = [];
            var begin = starts[span[0]];
            var end = starts[span[^1] + 1];
            var midi = phrase.GroupMidi[g];
            var tone = (int)Math.Round(midi);
            var note = new Dictionary<string, object>
            {
                ["position"] = Ticks(offsetMs + begin),
                ["duration"] = Math.Max(1, Ticks(end - begin)),
                ["tone"] = tone,
                ["lyric"] = "[" + string.Join(' ', span.Select(i => layout.Phonemes[i].Symbol)) + "]",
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
                ["tuning"] = (int)Math.Round((midi - tone) * 100),
                ["phoneme_expressions"] = colors.Length > 1 && colorIndex >= 0
                    ? Enumerable.Range(0, span.Count).Select(i => (object)new Dictionary<string, object> { ["index"] = i, ["abbr"] = "clr", ["value"] = colorIndex }).ToList()
                    : new List<object>(),
                ["phoneme_overrides"] = new List<object>(),
            };
            notes.Add(note);
        }
        return (notes, starts[^1]);
    }

    /// <summary>480 ticks per beat.</summary>
    private static int Ticks(double ms) => (int)Math.Round(ms * 480 * Bpm / 60000);
}
