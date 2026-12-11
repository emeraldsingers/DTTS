using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DiffTTS.Core.Audio;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Core.Prosody;

/// <summary>
/// Japanese from a VOICEVOX engine (HTTP API). The engine's audio query gives every mora's consonant and vowel length, so no aligner is needed;
/// its phoneme names (OpenJTalk) match DiffSinger Japanese banks. Words take the engine's reading. TtsVoice.Model is the engine URL, Speaker the style id.
/// </summary>
public sealed class VoicevoxRunReader(Rmvpe rmvpe, G2pSet? g2pSet, string? defaultUrl = null) : IRunReader
{
    public const string Engine = "voicevox";
    public const string DefaultUrl = "http://127.0.0.1:50021";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    public sealed record Mora(string Kana, string? Consonant, double ConsonantLength, string Vowel, double VowelLength);

    public RunTake Read(LanguageRun run, TtsVoice voice, char endMark)
    {
        var url = (voice.Model.Length > 0 ? voice.Model : defaultUrl ?? DefaultUrl).TrimEnd('/');
        var text = run.Text + (run.IsLast ? (endMark is '?' or '!' ? endMark.ToString() : "\u3002") : "");
        var query = Post($"{url}/audio_query?text={Uri.EscapeDataString(text)}&speaker={voice.Speaker}", null).AsObject();
        query["speedScale"] = voice.Speed <= 0 ? 1.0 : (double)voice.Speed;
        var wavBytes = Http.PostAsync($"{url}/synthesis?speaker={voice.Speaker}", JsonContent.Create(query)).Result;
        wavBytes.EnsureSuccessStatusCode();
        var audio = Wav.Read(wavBytes.Content.ReadAsStream());
        var (moras, timings) = Timeline(query);
        var g2p = g2pSet?.For(run.Lang) ?? throw new InvalidOperationException("VOICEVOX needs the voice's G2P to name phonemes.");
        var words = AssignMoras(run.Words, moras, timings, g2p);
        return new RunTake(words, rmvpe.Extract(audio.Samples, audio.SampleRate));
    }

    /// <summary>Moras of an audio query in order, with their start times in the synthesized audio (lengths are divided by the speed scale).</summary>
    public static (List<Mora> Moras, List<double> Starts) Timeline(JsonNode query)
    {
        var speed = query["speedScale"]?.GetValue<double>() ?? 1;
        var t = (query["prePhonemeLength"]?.GetValue<double>() ?? 0.1) / speed;
        var moras = new List<Mora>();
        var starts = new List<double>();
        foreach (var phrase in query["accent_phrases"]!.AsArray())
        {
            foreach (var m in phrase!["moras"]!.AsArray())
            {
                var mora = new Mora(
                    m!["text"]!.GetValue<string>(),
                    m["consonant"]?.GetValue<string>(),
                    (m["consonant_length"]?.GetValue<double>() ?? 0) / speed,
                    m["vowel"]!.GetValue<string>(),
                    m["vowel_length"]!.GetValue<double>() / speed);
                moras.Add(mora);
                starts.Add(t);
                t += mora.ConsonantLength + mora.VowelLength;
            }
            if (phrase["pause_mora"] is JsonObject pause)
            {
                t += pause["vowel_length"]!.GetValue<double>() / speed;
            }
        }
        return (moras, starts);
    }

    /// <summary>
    /// Gives each word the moras that spell its reading. Readings are matched character by character (edit distance), so words the engine reads differently still get their moras.
    /// The word is replaced by the engine's reading, phonemes named after the engine's phonemes.
    /// </summary>
    public static WordTiming?[] AssignMoras(IReadOnlyList<LaidWord> words, List<Mora> moras, List<double> starts, DsG2p g2p)
    {
        var ours = words.Select(w => JapaneseFrontend.ToHiragana(w.Reading ?? w.Text)).ToList();
        var theirs = string.Concat(moras.Select(m => JapaneseFrontend.ToHiragana(m.Kana)));
        var map = AlignChars(string.Concat(ours), theirs);
        var moraOfChar = new List<int>();
        for (var m = 0; m < moras.Count; m++)
        {
            moraOfChar.AddRange(Enumerable.Repeat(m, moras[m].Kana.Length));
        }

        var result = new WordTiming?[words.Count];
        var offset = 0;
        var nextMora = 0;
        for (var w = 0; w < words.Count; w++)
        {
            var end = offset + ours[w].Length;
            // Last engine character inside this word decides where its moras stop.
            var lastChar = Enumerable.Range(offset, ours[w].Length).Select(i => map[i]).Where(i => i >= 0).DefaultIfEmpty(-1).Max();
            offset = end;
            var lastMora = lastChar >= 0 ? moraOfChar[lastChar] : nextMora - 1;
            if (w == words.Count - 1)
            {
                lastMora = moras.Count - 1;
            }
            if (lastMora < nextMora)
            {
                continue;
            }
            var phonemes = new List<string>();
            var spans = new List<(double, double)?>();
            for (var m = nextMora; m <= lastMora; m++)
            {
                AddMora(moras[m], starts[m], g2p, phonemes, spans);
            }
            var reading = string.Concat(Enumerable.Range(nextMora, lastMora - nextMora + 1).Select(m => JapaneseFrontend.ToHiragana(moras[m].Kana)));
            result[w] = new WordTiming(starts[nextMora], starts[lastMora] + moras[lastMora].ConsonantLength + moras[lastMora].VowelLength, [.. spans],
                words[w] with { Phonemes = [.. phonemes], Rejected = [], Reading = reading });
            nextMora = lastMora + 1;
        }
        return result;
    }

    private static void AddMora(Mora mora, double start, DsG2p g2p, List<string> phonemes, List<(double, double)?> spans)
    {
        var vowelStart = start + mora.ConsonantLength;
        var vowelEnd = vowelStart + mora.VowelLength;
        if (mora.Consonant is { } c && Name(c, g2p) is { } consonant)
        {
            phonemes.Add(consonant);
            spans.Add((start, vowelStart));
        }
        var vowel = Name(mora.Vowel, g2p) ?? Name(mora.Vowel.ToLowerInvariant(), g2p);
        if (vowel is not null)
        {
            phonemes.Add(vowel);
            spans.Add((spans.Count > 0 && phonemes.Count == 1 ? start : vowelStart, vowelEnd));
        }
        else if (spans.Count > 0)
        {
            spans[^1] = (spans[^1]!.Value.Item1, vowelEnd);
        }
    }

    /// <summary>Voicebank symbol for an OpenJTalk phoneme name (adds the language prefix when the bank needs it).</summary>
    private static string? Name(string phoneme, DsG2p g2p)
    {
        var hint = g2p.Hint(phoneme);
        return hint.Phonemes.Length == 1 ? hint.Phonemes[0] : null;
    }

    /// <summary>For every character of <paramref name="a"/>, the index of the matching character of <paramref name="b"/> (-1 where it was dropped), by edit distance.</summary>
    public static int[] AlignChars(string a, string b)
    {
        var cost = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            cost[i, 0] = i;
        }
        for (var j = 0; j <= b.Length; j++)
        {
            cost[0, j] = j;
        }
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var sub = cost[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                cost[i, j] = Math.Min(sub, Math.Min(cost[i - 1, j] + 1, cost[i, j - 1] + 1));
            }
        }
        var map = Enumerable.Repeat(-1, a.Length).ToArray();
        int x = a.Length, y = b.Length;
        while (x > 0 && y > 0)
        {
            if (cost[x, y] == cost[x - 1, y - 1] + (a[x - 1] == b[y - 1] ? 0 : 1))
            {
                map[--x] = --y;
            }
            else if (cost[x, y] == cost[x - 1, y] + 1)
            {
                x--;
            }
            else
            {
                y--;
            }
        }
        return map;
    }

    /// <summary>Styles of the engine: (style id, "speaker / style").</summary>
    public static IReadOnlyList<(int Id, string Name)> Styles(string url)
    {
        var speakers = JsonNode.Parse(Http.GetStringAsync($"{url.TrimEnd('/')}/speakers").Result)!.AsArray();
        return [.. speakers.SelectMany(s => s!["styles"]!.AsArray().Select(st => (
            st!["id"]!.GetValue<int>(),
            $"{s["name"]!.GetValue<string>()} / {st["name"]!.GetValue<string>()}")))];
    }

    private static JsonNode Post(string url, JsonNode? body)
    {
        using var response = Http.PostAsync(url, body is null ? null : JsonContent.Create(body)).Result;
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"VOICEVOX {url}: {(int)response.StatusCode} {response.Content.ReadAsStringAsync().Result}");
        }
        return JsonNode.Parse(response.Content.ReadAsStringAsync().Result) ?? throw new InvalidDataException($"VOICEVOX {url} returned nothing.");
    }
}
