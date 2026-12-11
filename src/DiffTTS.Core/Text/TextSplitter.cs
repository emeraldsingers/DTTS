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

public sealed record TextToken(string Text, TokenKind Kind);

/// <summary>One sentence: rendered as one DiffSinger phrase.</summary>
public sealed record Sentence(IReadOnlyList<TextToken> Tokens, char EndMark);

/// <summary>Splits text into sentences, words, phoneme hints and pauses.</summary>
public static class TextSplitter
{
    private const string SentenceEnds = ".!?\u2026";
    private const string PauseMarks = ",;:\u2014\u2013()\"\u00ab\u00bb";

    public static IReadOnlyList<Sentence> Split(string text)
    {
        var sentences = new List<Sentence>();
        var tokens = new List<TextToken>();
        var word = new StringBuilder();

        void FlushWord()
        {
            if (word.Length > 0)
            {
                tokens.Add(new TextToken(word.ToString(), TokenKind.Word));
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
            if (c == '{')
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
                    tokens.Add(new TextToken(hint, TokenKind.PhonemeHint));
                }
                i = end;
            }
            else if (char.IsLetterOrDigit(c) || c == '\'' || c == '\u2019' || (c == '-' && word.Length > 0 && i + 1 < text.Length && char.IsLetter(text[i + 1])))
            {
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
}
