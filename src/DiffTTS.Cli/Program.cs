using DiffTTS.Core.Audio;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Onnx;
using Serilog;
using System.Globalization;

Log.Logger = new LoggerConfiguration().WriteTo.Console(standardErrorFromLevel: Serilog.Events.LogEventLevel.Verbose, formatProvider: CultureInfo.InvariantCulture).CreateLogger();

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("""
        Usage:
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
