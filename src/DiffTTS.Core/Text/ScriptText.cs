using System.Text.RegularExpressions;

namespace DiffTTS.Core.Text;

/// <summary>Cuts pasted text into script lines: one per non-empty row, and rows that are too long split at sentence ends.</summary>
public static partial class ScriptText
{
    /// <summary>A line longer than this is split; TTS engines and the editor work best with a few sentences at a time.</summary>
    public const int DefaultMaxChars = 240;

    /// <summary>The non-empty rows of <paramref name="text"/> (any newline style), each cut to at most <paramref name="maxChars"/> characters where it can be.</summary>
    public static IReadOnlyList<string> ToLines(string text, int maxChars = DefaultMaxChars)
    {
        var lines = new List<string>();
        foreach (var row in text.Split(['\r', '\n']))
        {
            var trimmed = row.Trim();
            if (trimmed.Length > 0)
            {
                lines.AddRange(Chunk(trimmed, maxChars));
            }
        }
        return lines;
    }

    /// <summary>True when pasting <paramref name="text"/> should become several lines instead of going into the text box as it is.</summary>
    public static bool NeedsSplitting(string text, int maxChars = DefaultMaxChars) => text.AsSpan().IndexOfAny('\r', '\n') >= 0 || text.Trim().Length > maxChars;

    private static List<string> Chunk(string row, int maxChars)
    {
        if (row.Length <= maxChars)
        {
            return [row];
        }
        var chunks = new List<string>();
        var current = "";
        foreach (var sentence in SentenceEnd().Split(row).Select(s => s.Trim()).Where(s => s.Length > 0))
        {
            if (sentence.Length > maxChars)
            {
                if (current.Length > 0)
                {
                    chunks.Add(current);
                    current = "";
                }
                chunks.AddRange(CutLong(sentence, maxChars));
            }
            else if (current.Length > 0 && current.Length + 1 + sentence.Length > maxChars)
            {
                chunks.Add(current);
                current = sentence;
            }
            else
            {
                current = current.Length == 0 ? sentence : current + " " + sentence;
            }
        }
        if (current.Length > 0)
        {
            chunks.Add(current);
        }
        return chunks;
    }

    /// <summary>A sentence with no end mark in reach: cut after the last comma-like mark or space before the limit, else at the limit.</summary>
    private static IEnumerable<string> CutLong(string sentence, int maxChars)
    {
        var rest = sentence;
        while (rest.Length > maxChars)
        {
            var window = rest[..maxChars];
            var cut = window.LastIndexOfAny([',', ';', ':', '\u3001', '\uff0c', '\uff1b', '\uff1a']) + 1;
            if (cut < maxChars / 3)
            {
                cut = window.LastIndexOf(' ') + 1;
            }
            if (cut < maxChars / 3)
            {
                cut = maxChars;
            }
            yield return rest[..cut].Trim();
            rest = rest[cut..].Trim();
        }
        if (rest.Length > 0)
        {
            yield return rest;
        }
    }

    // After . ! ? ... and their CJK forms (with closing quotes or brackets) and a space, or right after a CJK end mark.
    [GeneratedRegex("(?<=[\u3002\uff01\uff1f])|(?<=[.!?\u2026]['\"\u201d\u00bb)]*)\\s+")]
    private static partial Regex SentenceEnd();
}
