using System.Text;

namespace DiffTTS.Core.Text;

public enum TokenKind
{
    Word,
    /// <summary>Phonemes typed by the user in braces: {ru/p ru/rj ...}.</summary>
    PhonemeHint,
    /// <summary>Pause inside a sentence (comma, dash, ...).</summary>
    Pause,
}

/// <param name="Lang">Language from a &lt;xx&gt;...&lt;/xx&gt; tag; null means detect from the script.</param>
public sealed record TextToken(string Text, TokenKind Kind, string? Lang = null);

/// <summary>One sentence: rendered as one DiffSinger phrase.</summary>
public sealed record Sentence(IReadOnlyList<TextToken> Tokens, char EndMark);

/// <summary>Splits text into sentences, words, phoneme hints and pauses. &lt;en&gt;...&lt;/en&gt; marks the language of the enclosed words.</summary>
public static class TextSplitter
{
    // Includes the CJK full stop, full-width ! and ?, the ideographic comma and full-width punctuation.
    private const string SentenceEnds = ".!?\u2026\u3002\uFF01\uFF1F";
    private const string PauseMarks = ",;:\u2014\u2013()\"\u00ab\u00bb\u3001\uFF0C\uFF1B\uFF1A\u300C\u300D\u300E\u300F\uFF08\uFF09";

    public static IReadOnlyList<Sentence> Split(string text)
    {
        var sentences = new List<Sentence>();
        var tokens = new List<TextToken>();
        var word = new StringBuilder();
        string? lang = null;

        void FlushWord()
        {
            if (word.Length > 0)
            {
                tokens.Add(new TextToken(word.ToString(), TokenKind.Word, lang));
                word.Clear();
            }
        }

        void AddPause()
        {
            FlushWord();
            if (tokens.Count > 0 && tokens[^1].Kind != TokenKind.Pause)
            {
                tokens.Add(new TextToken(",", TokenKind.Pause));
            }
        }

        void EndSentence(char mark)
        {
            FlushWord();
            while (tokens.Count > 0 && tokens[^1].Kind == TokenKind.Pause)
            {
                tokens.RemoveAt(tokens.Count - 1);
            }
            if (tokens.Count > 0)
            {
                sentences.Add(new Sentence([.. tokens], mark));
            }
            tokens.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '<' && TryReadTag(text, i, out var tagLang, out var tagEnd))
            {
                FlushWord();
                lang = tagLang;
                i = tagEnd;
            }
            else if (c == '{')
            {
                FlushWord();
                var end = text.IndexOf('}', i + 1);
                if (end < 0)
                {
                    end = text.Length;
                }
                var hint = text[(i + 1)..end].Trim();
                if (hint.Length > 0)
                {
                    tokens.Add(new TextToken(hint, TokenKind.PhonemeHint, lang));
                }
                i = end;
            }
            else if (char.IsLetterOrDigit(c) || c == '\'' || c == '\u2019' || c == '\u30FC' || (c == '-' && word.Length > 0 && i + 1 < text.Length && char.IsLetter(text[i + 1])))
            {
                // CJK text has no spaces: a switch between CJK and other scripts ends the word.
                if (word.Length > 0 && IsCjk(word[^1]) != IsCjk(c))
                {
                    FlushWord();
                }
                word.Append(c);
            }
            else if (SentenceEnds.Contains(c, StringComparison.Ordinal))
            {
                var mark = c;
                while (i + 1 < text.Length && SentenceEnds.Contains(text[i + 1], StringComparison.Ordinal))
                {
                    i++;
                    if (text[i] is '?' or '!')
                    {
                        mark = text[i];
                    }
                }
                EndSentence(mark);
            }
            else if (PauseMarks.Contains(c, StringComparison.Ordinal) || c == '-')
            {
                AddPause();
            }
            else if (c == '\n')
            {
                EndSentence('.');
            }
            else
            {
                FlushWord();
            }
        }
        EndSentence('.');
        return sentences;
    }

    private static bool IsCjk(char c) => c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or '\u3005' or >= '\uFF66' and <= '\uFF9F';

    /// <summary>Reads "&lt;xx&gt;" (sets the language) or "&lt;/xx&gt;" (clears it) at <paramref name="start"/>.</summary>
    private static bool TryReadTag(string text, int start, out string? lang, out int end)
    {
        lang = null;
        end = text.IndexOf('>', start);
        if (end < 0 || end - start > 8)
        {
            return false;
        }
        var body = text[(start + 1)..end];
        var closing = body.StartsWith('/');
        var code = closing ? body[1..] : body;
        if (code.Length is < 2 or > 3 || !code.All(char.IsAsciiLetterLower))
        {
            return false;
        }
        lang = closing ? null : code;
        return true;
    }
}
