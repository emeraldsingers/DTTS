// Supertonic 3 inference with ONNX Runtime. The text preprocessing, chunking and the four-model pipeline (duration predictor, text encoder, flow-matching
// vector estimator, vocoder) follow the C# example of https://github.com/Supertone-Inc/supertonic (csharp/Helper.cs), which is MIT licensed:
// Copyright (c) 2025 Supertone Inc. The model weights have their own license (OpenRAIL-M).
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace DiffTTS.SupertonicHost;

/// <summary>A voice style: the two tensors that make a voice (style_ttl for the encoder and estimator, style_dp for the duration predictor).</summary>
internal sealed record VoiceStyle(float[] Ttl, int[] TtlShape, float[] Dp, int[] DpShape);

internal sealed partial class SupertonicPipeline : IDisposable
{
    private static readonly string[] Languages = ["en", "ko", "ja", "ar", "bg", "cs", "da", "de", "el", "es", "et", "fi", "fr", "hi", "hr", "hu", "id", "it", "lt", "lv", "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "tr", "uk", "vi", "na"];

    private readonly InferenceSession durationPredictor;
    private readonly InferenceSession textEncoder;
    private readonly InferenceSession vectorEstimator;
    private readonly InferenceSession vocoder;
    private readonly long[] indexer;
    private readonly int baseChunkSize;
    private readonly int chunkCompressFactor;
    private readonly int latentDim;
    private readonly Dictionary<string, VoiceStyle> styles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Random random = new();

    public SupertonicPipeline(string modelDir, Func<SessionOptions> options)
    {
        var onnx = Path.Combine(modelDir, "onnx");
        Dir = modelDir;
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(onnx, "tts.json")));
        var root = config.RootElement;
        SampleRate = root.GetProperty("ae").GetProperty("sample_rate").GetInt32();
        baseChunkSize = root.GetProperty("ae").GetProperty("base_chunk_size").GetInt32();
        chunkCompressFactor = root.GetProperty("ttl").GetProperty("chunk_compress_factor").GetInt32();
        latentDim = root.GetProperty("ttl").GetProperty("latent_dim").GetInt32();
        indexer = JsonSerializer.Deserialize<long[]>(File.ReadAllText(Path.Combine(onnx, "unicode_indexer.json"))) ?? throw new InvalidDataException("unicode_indexer.json is empty.");
        durationPredictor = new InferenceSession(Path.Combine(onnx, "duration_predictor.onnx"), options());
        textEncoder = new InferenceSession(Path.Combine(onnx, "text_encoder.onnx"), options());
        vectorEstimator = new InferenceSession(Path.Combine(onnx, "vector_estimator.onnx"), options());
        vocoder = new InferenceSession(Path.Combine(onnx, "vocoder.onnx"), options());
    }

    public string Dir { get; }

    public int SampleRate { get; }

    /// <summary>Names of the voice style files (without .json), sorted.</summary>
    public IReadOnlyList<string> Voices() =>
        Directory.Exists(Path.Combine(Dir, "voice_styles")) ? [.. Directory.GetFiles(Path.Combine(Dir, "voice_styles"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal)] : [];

    public (float[] Samples, double Seconds) Synthesize(string text, string lang, string voice, float speed, int steps)
    {
        var style = Style(voice);
        var maxLength = lang is "ko" or "ja" ? 120 : 300;
        var samples = new List<float>();
        var seconds = 0.0;
        foreach (var chunk in ChunkText(text, maxLength))
        {
            var (wav, duration) = Infer(chunk, lang, style, steps, speed);
            if (samples.Count > 0)
            {
                // Silence between chunks, as in the reference implementation.
                samples.AddRange(new float[(int)(0.3 * SampleRate)]);
                seconds += 0.3;
            }
            samples.AddRange(wav);
            seconds += duration;
        }
        return ([.. samples], seconds);
    }

    private VoiceStyle Style(string name)
    {
        if (styles.TryGetValue(name, out var cached))
        {
            return cached;
        }
        var path = Path.Combine(Dir, "voice_styles", name + ".json");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Supertonic voice style {name} not found in {Dir}/voice_styles.", path);
        }
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var (ttl, ttlShape) = ReadTensor(document.RootElement.GetProperty("style_ttl"));
        var (dp, dpShape) = ReadTensor(document.RootElement.GetProperty("style_dp"));
        return styles[name] = new VoiceStyle(ttl, ttlShape, dp, dpShape);
    }

    private static (float[] Data, int[] Shape) ReadTensor(JsonElement element)
    {
        var shape = element.GetProperty("dims").EnumerateArray().Select(d => d.GetInt32()).ToArray();
        var data = new List<float>();
        void Flatten(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in e.EnumerateArray())
                {
                    Flatten(child);
                }
            }
            else
            {
                data.Add(e.GetSingle());
            }
        }
        Flatten(element.GetProperty("data"));
        return ([.. data], shape);
    }

    private (float[] Wav, double Seconds) Infer(string text, string lang, VoiceStyle style, int steps, float speed)
    {
        var ids = Encode(Preprocess(text, lang));
        var length = ids.Length;
        var textIds = new DenseTensor<long>(ids, [1, length]);
        var textMask = new DenseTensor<float>(Enumerable.Repeat(1f, length).ToArray(), [1, 1, length]);
        var styleTtl = new DenseTensor<float>(style.Ttl, style.TtlShape);
        var styleDp = new DenseTensor<float>(style.Dp, style.DpShape);

        using var dpOutputs = durationPredictor.Run([NamedOnnxValue.CreateFromTensor("text_ids", textIds), NamedOnnxValue.CreateFromTensor("style_dp", styleDp), NamedOnnxValue.CreateFromTensor("text_mask", textMask)]);
        var seconds = dpOutputs.First(o => o.Name == "duration").AsTensor<float>().ToArray()[0] / speed;

        using var encoded = textEncoder.Run([NamedOnnxValue.CreateFromTensor("text_ids", textIds), NamedOnnxValue.CreateFromTensor("style_ttl", styleTtl), NamedOnnxValue.CreateFromTensor("text_mask", textMask)]);
        var textEmbedding = encoded.First(o => o.Name == "text_emb").AsTensor<float>();

        var chunk = baseChunkSize * chunkCompressFactor;
        var latentLength = (int)Math.Ceiling(seconds * SampleRate / chunk);
        var channels = latentDim * chunkCompressFactor;
        var latent = new float[channels * latentLength];
        for (var i = 0; i < latent.Length; i++)
        {
            // Box-Muller: standard normal noise as the start of the flow.
            var u1 = 1.0 - random.NextDouble();
            var u2 = 1.0 - random.NextDouble();
            latent[i] = (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
        }
        var latentMask = new DenseTensor<float>(Enumerable.Repeat(1f, latentLength).ToArray(), [1, 1, latentLength]);
        for (var step = 0; step < steps; step++)
        {
            using var estimate = vectorEstimator.Run(
            [
                NamedOnnxValue.CreateFromTensor("noisy_latent", new DenseTensor<float>(latent, [1, channels, latentLength])),
                NamedOnnxValue.CreateFromTensor("text_emb", textEmbedding),
                NamedOnnxValue.CreateFromTensor("style_ttl", styleTtl),
                NamedOnnxValue.CreateFromTensor("text_mask", textMask),
                NamedOnnxValue.CreateFromTensor("latent_mask", latentMask),
                NamedOnnxValue.CreateFromTensor("total_step", new DenseTensor<float>(new float[] { steps }, new[] { 1 })),
                NamedOnnxValue.CreateFromTensor("current_step", new DenseTensor<float>(new float[] { step }, new[] { 1 })),
            ]);
            latent = estimate.First(o => o.Name == "denoised_latent").AsTensor<float>().ToArray();
        }
        using var audio = vocoder.Run([NamedOnnxValue.CreateFromTensor("latent", new DenseTensor<float>(latent, [1, channels, latentLength]))]);
        var wav = audio.First(o => o.Name == "wav_tts").AsTensor<float>().ToArray();
        // The vocoder pads to whole latent chunks; keep what the duration asks for.
        var keep = Math.Min(wav.Length, (int)(seconds * SampleRate));
        return (wav[..keep], seconds);
    }

    private long[] Encode(string text)
    {
        var ids = new long[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            ids[i] = text[i] < indexer.Length ? indexer[text[i]] : 0;
        }
        return ids;
    }

    /// <summary>Normalizes the text the way the model was trained and wraps it in language tags.</summary>
    internal static string Preprocess(string text, string lang)
    {
        if (!Languages.Contains(lang))
        {
            throw new ArgumentException($"Supertonic has no language {lang}. Available: {string.Join(", ", Languages)}.");
        }
        text = text.Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            var v = rune.Value;
            var emoji = v is >= 0x1F300 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF or >= 0x1F1E6 and <= 0x1F1FF;
            if (!emoji)
            {
                builder.Append(rune.ToString());
            }
        }
        text = builder.ToString();
        foreach (var (from, to) in new (string, string)[] { ("\u2013", "-"), ("\u2011", "-"), ("\u2014", "-"), ("_", " "), ("\u201C", "\""), ("\u201D", "\""), ("\u2018", "'"), ("\u2019", "'"), ("\u00B4", "'"), ("`", "'"), ("[", " "), ("]", " "), ("|", " "), ("/", " "), ("#", " "), ("\u2192", " "), ("\u2190", " ") })
        {
            text = text.Replace(from, to, StringComparison.Ordinal);
        }
        text = SpecialSymbols().Replace(text, "");
        text = text.Replace("@", " at ", StringComparison.Ordinal).Replace("e.g.,", "for example, ", StringComparison.Ordinal).Replace("i.e.,", "that is, ", StringComparison.Ordinal);
        foreach (var mark in new[] { ",", ".", "!", "?", ";", ":", "'" })
        {
            text = text.Replace(" " + mark, mark, StringComparison.Ordinal);
        }
        while (text.Contains("\"\"", StringComparison.Ordinal))
        {
            text = text.Replace("\"\"", "\"", StringComparison.Ordinal);
        }
        while (text.Contains("''", StringComparison.Ordinal))
        {
            text = text.Replace("''", "'", StringComparison.Ordinal);
        }
        text = Spaces().Replace(text, " ").Trim();
        if (!EndsWithPunctuation().IsMatch(text))
        {
            text += ".";
        }
        return $"<{lang}>{text}</{lang}>";
    }

    /// <summary>Splits long text at sentence ends into chunks of at most <paramref name="maxLength"/> characters.</summary>
    internal static List<string> ChunkText(string text, int maxLength)
    {
        var chunks = new List<string>();
        foreach (var paragraph in Paragraphs().Split(text.Trim()).Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var current = "";
            foreach (var sentence in Sentences().Split(paragraph).Where(s => s.Length > 0))
            {
                if (current.Length + sentence.Length + 1 <= maxLength)
                {
                    current += (current.Length > 0 ? " " : "") + sentence;
                }
                else
                {
                    if (current.Length > 0)
                    {
                        chunks.Add(current.Trim());
                    }
                    current = sentence;
                }
            }
            if (current.Length > 0)
            {
                chunks.Add(current.Trim());
            }
        }
        if (chunks.Count == 0)
        {
            chunks.Add(text.Trim());
        }
        return chunks;
    }

    [GeneratedRegex(@"[\u2665\u2606\u2661\u00A9\\]")]
    private static partial Regex SpecialSymbols();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[.!?;:,'\u0022\u201C\u201D\u2018\u2019)\]}\u2026\u3002\u300D\u300F\u3011\u3009\u300B\u203A\u00BB]$")]
    private static partial Regex EndsWithPunctuation();

    [GeneratedRegex(@"\n\s*\n+")]
    private static partial Regex Paragraphs();

    [GeneratedRegex(@"(?<!Mr\.|Mrs\.|Ms\.|Dr\.|Prof\.|Sr\.|Jr\.|Ph\.D\.|etc\.|e\.g\.|i\.e\.|vs\.|Inc\.|Ltd\.|Co\.|Corp\.|St\.|Ave\.|Blvd\.)(?<!\b[A-Z]\.)(?<=[.!?])\s+")]
    private static partial Regex Sentences();

    public void Dispose()
    {
        durationPredictor.Dispose();
        textEncoder.Dispose();
        vectorEstimator.Dispose();
        vocoder.Dispose();
    }
}
