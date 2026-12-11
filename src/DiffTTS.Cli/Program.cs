using DiffTTS.Core.Audio;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;
using DiffTTS.Core.Onnx;
using Serilog;
using System.Globalization;

Log.Logger = new LoggerConfiguration().WriteTo.Console(standardErrorFromLevel: Serilog.Events.LogEventLevel.Verbose, formatProvider: CultureInfo.InvariantCulture).CreateLogger();

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("""
        Usage:
          difftts render --singer <OpenUtau singer dir> --text "..." [--lang ru] [--speaker name] [--midi 57] [--speed 1.0]
                         [--steps 20] [--runner cpu|cuda|directml] --out out.wav
          difftts render-phonemes --acoustic <dsconfig.yaml> [--variance <dsconfig.yaml>] [--vocoder <vocoder.yaml>]
                                  --phonemes "SP ru/p ru/rr ..." [--dur-ms 120 | --dur-ms "80,120,..."] [--midi 57]
                                  [--speaker name] [--steps 20] [--runner cpu|cuda|directml] --out out.wav
        """);
    return 0;
}

var options = ParseOptions(args.Skip(1));
OnnxSessions.Runner = Enum.Parse<OnnxRunner>(options.GetValueOrDefault("runner", "cpu"), ignoreCase: true);

switch (args[0])
{
    case "render":
        RenderText(options);
        return 0;
    case "render-phonemes":
        RenderPhonemes(options);
        return 0;
    default:
        Console.Error.WriteLine($"Unknown command {args[0]}");
        return 2;
}

static void RenderPhonemes(Dictionary<string, string> options)
{
    var acousticFiles = DsModelFiles.Load(Required(options, "acoustic"));
    var vocoderPath = options.GetValueOrDefault("vocoder") ?? DsVocoder.Locate(acousticFiles, null)
        ?? throw new InvalidOperationException("No vocoder found next to the acoustic dsconfig; pass --vocoder.");
    var variance = options.TryGetValue("variance", out var variancePath) ? new DsVariance(DsModelFiles.Load(variancePath)) : null;
    using var synth = new DsSynthesizer(new DsAcoustic(acousticFiles), new DsVocoder(vocoderPath), variance);

    var phonemes = Required(options, "phonemes").Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var durText = options.GetValueOrDefault("dur-ms", "120");
    var durs = durText.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
    if (durs.Length != 1 && durs.Length != phonemes.Length)
    {
        throw new ArgumentException($"--dur-ms has {durs.Length} values for {phonemes.Length} phonemes.");
    }
    var phones = phonemes.Select((p, i) => (p, durs.Length == 1 ? durs[0] : durs[i])).ToList();
    var phrase = DsPhrase.FromMilliseconds(phones, synth.FrameMs, float.Parse(options.GetValueOrDefault("midi", "57"), CultureInfo.InvariantCulture));
    phrase.Speaker = options.GetValueOrDefault("speaker");
    var settings = new DsRenderSettings { Steps = int.Parse(options.GetValueOrDefault("steps", "20"), CultureInfo.InvariantCulture) };

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var samples = synth.Render(phrase, settings);
    var outPath = Required(options, "out");
    Wav.WriteMono16(outPath, samples, synth.SampleRate);
    Log.Information("Wrote {Path}: {Seconds:F2} s of audio in {Elapsed} ms", outPath, samples.Length / (double)synth.SampleRate, sw.ElapsedMilliseconds);
}

static void RenderText(Dictionary<string, string> options)
{
    using var voice = DsVoice.Load(DsVoiceSpec.FromOpenUtauSinger(Required(options, "singer")));
    if (voice.Duration is null)
    {
        throw new InvalidOperationException("This singer has no dsdur model; DS-only rendering needs one.");
    }
    var g2p = voice.CreateG2p(LanguageProfiles.ForLanguage(options.GetValueOrDefault("lang", "ru")));
    var speaker = options.GetValueOrDefault("speaker");
    var prosody = new DsOnlySettings
    {
        BaseMidi = float.Parse(options.GetValueOrDefault("midi", "57"), CultureInfo.InvariantCulture),
        Speed = double.Parse(options.GetValueOrDefault("speed", "1.0"), CultureInfo.InvariantCulture),
    };
    var settings = new DsRenderSettings { Steps = int.Parse(options.GetValueOrDefault("steps", "20"), CultureInfo.InvariantCulture) };
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var audio = new List<float>();
    var gap = new float[voice.Synthesizer.SampleRate * 3 / 10];
    foreach (var sentence in TextSplitter.Split(Required(options, "text")))
    {
        var layout = PhraseLayout.Build(sentence, g2p);
        foreach (var word in layout.Words.Where(w => w.Rejected.Length > 0 || w.Phonemes.Length == 0))
        {
            Log.Warning("Word {Word}: rejected [{Rejected}]", word.Text, string.Join(" ", word.Rejected));
        }
        var timed = DsOnlyProsody.Time(layout, voice.Duration, prosody, speaker);
        Log.Information("{Phonemes}", string.Join(" ", layout.Phonemes.Skip(1).Select((p, i) => $"{p.Symbol}:{timed.DurationsMs[i + 1]:F0}")));
        audio.AddRange(PhraseRenderer.Render(timed, voice, speaker, settings));
        audio.AddRange(gap);
    }
    var outPath = Required(options, "out");
    Wav.WriteMono16(outPath, [.. audio], voice.Synthesizer.SampleRate);
    Log.Information("Wrote {Path}: {Seconds:F2} s of audio in {Elapsed} ms", outPath, audio.Count / (double)voice.Synthesizer.SampleRate, sw.ElapsedMilliseconds);
}

static string Required(Dictionary<string, string> options, string name) =>
    options.TryGetValue(name, out var value) ? value : throw new ArgumentException($"--{name} is required.");

static Dictionary<string, string> ParseOptions(IEnumerable<string> args)
{
    var result = new Dictionary<string, string>();
    string? key = null;
    foreach (var arg in args)
    {
        if (arg.StartsWith("--", StringComparison.Ordinal))
        {
            key = arg[2..];
            result[key] = "true";
        }
        else if (key is not null)
        {
            result[key] = arg;
            key = null;
        }
    }
    return result;
}
