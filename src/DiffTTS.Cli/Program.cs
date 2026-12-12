using System.Globalization;
using DiffTTS.Core.Audio;
using DiffTTS.Core.Components;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Onnx;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;
using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console(standardErrorFromLevel: Serilog.Events.LogEventLevel.Verbose, formatProvider: CultureInfo.InvariantCulture).CreateLogger();

const string Usage = """
    Usage:
      difftts voice speakers --singer <OpenUtau singer dir>
      difftts voice create --singer <dir> --name <name> [--speaker <acoustic speaker>] [--lang ru]
                           [--variance <dsconfig>] [--pitch <dsconfig>] [--dur <dsconfig>] [--vocoder <vocoder.yaml>]
                           [--variance-speaker s] [--pitch-speaker s] [--dur-speaker s] [--midi 57] [--force]
      difftts voice list
      difftts voicevox styles [--url http://127.0.0.1:50021]
      difftts deps list
      difftts deps install <id>... [--yes] [--force]
      difftts deps remove <id>... [--yes]
      difftts deps verify [<id>...] [--full]
      difftts voice check <name|preset.json>
      difftts render (--voice <name|preset.json> | --singer <dir> [--speaker s] [--lang ru]) --text "..." [--speed 1.0] [--midi 57] --out out.wav
                     [--rhythm <tts>] [--intonation <tts>] [--rhythm-<lang> <tts>] [--intonation-<lang> <tts>] [--dur-mode aligned|groups] [--pitch-mode tts|dsPitch|blend] [--range 1.0]
        <tts> is engine:modelDir[#speaker], e.g. sherpa-vits:/path/vits-piper-ru_RU-denis-medium, sherpa-kokoro:/path/kokoro#3,
              voicevox:http://127.0.0.1:50021#3 (style id), or "ds" for DiffSinger only.
      difftts ustx --script <script.dttsx> --out <project.ustx>   (needs a script saved with rendered takes)
      difftts render-phonemes --acoustic <dsconfig> [--variance <dsconfig>] [--vocoder <yaml>] --phonemes "..." [--dur-ms 120] [--midi 57] --out out.wav

    Common options: --runner cpu|cuda|directml, --deps <OpenUtau Dependencies dir>, --voices <dir> (default DIFFTTS_HOME/voices or next to the executable)
    """;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine(Usage);
    return 0;
}

var positional = args.TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
var options = ParseOptions(args.Skip(positional.Length));
OnnxSessions.Runner = Enum.Parse<OnnxRunner>(options.GetValueOrDefault("runner", "cpu"), ignoreCase: true);
var store = options.TryGetValue("voices", out var voicesDir) ? new PresetStore(voicesDir) : PresetStore.Default();
var tools = ToolPaths.Load();
var deps = options.GetValueOrDefault("deps") ?? tools.OpenUtauDependencies;

try
{
    return positional switch
    {
        ["voice", "speakers"] => VoiceSpeakers(options),
        ["voice", "create"] => VoiceCreate(options, store, deps),
        ["voice", "list"] => VoiceList(store),
        ["voicevox", "styles"] => VoicevoxStyles(options, tools),
        ["deps", "list"] => DepsCommands.List(new ComponentManager(ToolPaths.Home)),
        ["deps", "install", .. var ids] => await DepsCommands.InstallAsync(new ComponentManager(ToolPaths.Home), ids, options.ContainsKey("yes"), options.ContainsKey("force"), Cancellation()),
        ["deps", "remove", .. var ids] => await DepsCommands.RemoveAsync(new ComponentManager(ToolPaths.Home), ids, options.ContainsKey("yes"), Cancellation()),
        ["deps", "verify", .. var ids] => await DepsCommands.VerifyAsync(new ComponentManager(ToolPaths.Home), ids, options.ContainsKey("full"), Cancellation()),
        ["voice", "check", var name] => VoiceCheck(store.Load(name), deps),
        ["render"] => RenderText(options, store, deps, tools),
        ["ustx"] => ExportUstx(options, store, tools),
        ["render-phonemes"] => RenderPhonemes(options),
        _ => Fail($"Unknown command: {string.Join(" ", positional)}\n{Usage}"),
    };
}
catch (Exception e) when (e is ArgumentException or InvalidDataException or IOException or InvalidOperationException or NotSupportedException or HttpRequestException)
{
    Log.Error("{Message}", e.Message);
    return 1;
}

static CancellationToken Cancellation()
{
    var source = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        source.Cancel();
    };
    return source.Token;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 2;
}

static int VoiceSpeakers(Dictionary<string, string> options)
{
    var singer = Required(options, "singer");
    var spec = DsVoiceSpec.FromOpenUtauSinger(singer);
    Console.WriteLine($"Singer: {OpenUtauSinger.DisplayName(singer) ?? singer}");
    foreach (var sub in OpenUtauSinger.Subbanks(singer))
    {
        Console.WriteLine($"  subbank \"{sub.Color}\" -> {sub.Suffix}");
    }
    foreach (var (role, path) in new[] { ("acoustic", spec.Acoustic), ("variance", spec.Variance), ("pitch", spec.Pitch), ("dur", spec.Dur) })
    {
        if (path is null)
        {
            continue;
        }
        var names = DsModelFiles.Load(path).Speakers?.Names ?? [];
        Console.WriteLine($"{role}: {path}\n  speakers: {(names.Count == 0 ? "(single speaker)" : string.Join(", ", names))}");
    }
    return 0;
}

static int VoiceCreate(Dictionary<string, string> options, PresetStore store, string? deps)
{
    var singer = Required(options, "singer");
    var name = Required(options, "name");
    var lang = options.GetValueOrDefault("lang", "ru");
    var basePreset = OpenUtauSinger.CreatePreset(singer, name, null, lang);
    var models = basePreset.Models with
    {
        Variance = Full(options.GetValueOrDefault("variance")) ?? basePreset.Models.Variance,
        Pitch = Full(options.GetValueOrDefault("pitch")) ?? basePreset.Models.Pitch,
        Dur = Full(options.GetValueOrDefault("dur")) ?? basePreset.Models.Dur,
        Vocoder = Full(options.GetValueOrDefault("vocoder")) ?? basePreset.Models.Vocoder,
    };
    var overrides = new SpeakerSelection(null, options.GetValueOrDefault("variance-speaker"), options.GetValueOrDefault("pitch-speaker"), options.GetValueOrDefault("dur-speaker"));
    var report = SpeakerMatcher.Match(models, options.GetValueOrDefault("speaker"), overrides);
    foreach (var m in report.Models)
    {
        Console.WriteLine($"  {m.Role,-8} speaker: {m.Chosen ?? "(none)"}{(m.Matched ? "" : "  <- no embed with that name, fell back to the first")}");
    }
    var preset = basePreset with
    {
        Models = models,
        Speakers = report.Selection,
        Prosody = basePreset.Prosody with { BaseMidi = float.Parse(options.GetValueOrDefault("midi", "57"), CultureInfo.InvariantCulture) },
    };
    var path = store.PathFor(name);
    if (File.Exists(path) && !options.ContainsKey("force"))
    {
        return Fail($"{path} exists; pass --force to overwrite.");
    }
    var issues = VoiceValidator.Validate(preset, deps);
    PrintIssues(issues);
    store.Save(preset);
    Console.WriteLine($"Saved {path}");
    return issues.Any(i => i.Severity == IssueSeverity.Error) ? 1 : 0;
}

static int VoicevoxStyles(Dictionary<string, string> options, ToolPaths tools)
{
    // Starts the configured engine when nothing answers, and stops it again afterwards.
    using var services = new ProsodyServices(tools);
    foreach (var style in services.VoicevoxStyles(options.GetValueOrDefault("url")))
    {
        Console.WriteLine($"{style.Id,4}  {style.Name}");
    }
    return 0;
}

static int VoiceList(PresetStore store)
{
    foreach (var name in store.Names())
    {
        var preset = store.Load(name);
        Console.WriteLine($"{name}: {preset.Language}, speaker {preset.Speakers.Acoustic ?? "-"}, {preset.Models.Acoustic}");
    }
    return 0;
}

static int VoiceCheck(VoicePreset preset, string? deps)
{
    var issues = VoiceValidator.Validate(preset, deps);
    PrintIssues(issues);
    if (issues.Count == 0)
    {
        Console.WriteLine("OK");
    }
    return issues.Any(i => i.Severity == IssueSeverity.Error) ? 1 : 0;
}

static int RenderText(Dictionary<string, string> options, PresetStore store, string? deps, ToolPaths tools)
{
    var preset = options.TryGetValue("voice", out var voice)
        ? store.Load(voice)
        : OpenUtauSinger.CreatePreset(Required(options, "singer"), "adhoc", options.GetValueOrDefault("speaker"), options.GetValueOrDefault("lang", "ru"));
    preset = preset with
    {
        Prosody = preset.Prosody with
        {
            Speed = options.TryGetValue("speed", out var speed) ? double.Parse(speed, CultureInfo.InvariantCulture) : preset.Prosody.Speed,
            BaseMidi = options.TryGetValue("midi", out var midi) ? float.Parse(midi, CultureInfo.InvariantCulture) : preset.Prosody.BaseMidi,
            Rhythm = options.TryGetValue("rhythm", out var rhythm) ? ParseTts(rhythm) : preset.Prosody.Rhythm,
            Intonation = options.TryGetValue("intonation", out var intonation) ? ParseTts(intonation) : preset.Prosody.Intonation,
            DurationMode = options.TryGetValue("dur-mode", out var durMode) ? Enum.Parse<DurationMode>(durMode, ignoreCase: true) : preset.Prosody.DurationMode,
            PitchMode = options.TryGetValue("pitch-mode", out var pitchMode) ? Enum.Parse<PitchMode>(pitchMode, ignoreCase: true) : preset.Prosody.PitchMode,
            PitchRange = options.TryGetValue("range", out var range) ? float.Parse(range, CultureInfo.InvariantCulture) : preset.Prosody.PitchRange,
            Languages = LanguageVoiceOptions(options, preset.Prosody.Languages),
        },
        Render = preset.Render with { Steps = options.TryGetValue("steps", out var steps) ? int.Parse(steps, CultureInfo.InvariantCulture) : preset.Render.Steps },
    };
    var errors = VoiceValidator.Validate(preset, deps).Where(i => i.Severity == IssueSeverity.Error).ToList();
    if (errors.Count > 0)
    {
        PrintIssues(errors);
        return 1;
    }
    var sw = System.Diagnostics.Stopwatch.StartNew();
    using var services = new ProsodyServices(tools with { OpenUtauDependencies = deps });
    using var tts = new TextToSpeech(preset, services);
    var dump = options.ContainsKey("dump");
    var gap = new float[(int)(tts.SampleRate * preset.Prosody.SentencePauseMs / 1000)];
    var collected = new List<float>();
    foreach (var layout in tts.Layout(Required(options, "text")))
    {
        foreach (var w in layout.Words.Where(w => w.Rejected.Length > 0))
        {
            Log.Warning("Word {Word}: unsupported phonemes [{Rejected}]", w.Text, string.Join(" ", w.Rejected));
        }
        var timed = tts.Time(layout);
        if (dump)
        {
            DumpPhrase(timed);
        }
        if (collected.Count > 0)
        {
            collected.AddRange(gap);
        }
        collected.AddRange(tts.Render(timed));
    }
    var audio = collected.ToArray();
    var outPath = Required(options, "out");
    Wav.WriteMono16(outPath, audio, tts.SampleRate);
    Log.Information("Wrote {Path}: {Seconds:F2} s of audio in {Elapsed} ms", outPath, audio.Length / (double)tts.SampleRate, sw.ElapsedMilliseconds);
    return 0;
}

static int ExportUstx(Dictionary<string, string> options, PresetStore store, ToolPaths tools)
{
    var script = DiffTTS.Core.Editing.DttsScript.Load(Required(options, "script"));
    var lines = new List<DiffTTS.Core.Editing.UstxLine>();
    foreach (var line in script.Lines.Where(l => l.Phrases is { Count: > 0 }))
    {
        var preset = store.Load(line.Voice);
        preset = preset with { Language = line.Settings.Language ?? preset.Language };
        using var services = new ProsodyServices(tools);
        using var tts = new TextToSpeech(preset, services);
        var singerDir = SingerInfo.DirectoryOf(preset);
        var subbanks = OpenUtauSinger.Subbanks(singerDir);
        var color = line.Settings.Speaker is { } speaker ? subbanks.FirstOrDefault(b => b.Suffix.EndsWith(speaker, StringComparison.OrdinalIgnoreCase))?.Color : null;
        var shift = line.Settings.PitchShift - line.TakePitchShift;
        var profile = DiffTTS.Core.G2p.LanguageProfiles.All.FirstOrDefault(p => p.LangCode == preset.Language) ?? DiffTTS.Core.G2p.LanguageProfiles.Generic;
        lines.Add(new DiffTTS.Core.Editing.UstxLine(singerDir, subbanks, color, profile.Name, line.Text,
            [.. line.Phrases!.Select(p => p.ToTimed(tts.G2p).Shifted(shift))], line.Settings.PauseAfterMs,
            preset.Prosody.ToPitchSettings() with { CenterMidi = preset.Prosody.BaseMidi + line.Settings.PitchShift, Range = line.Settings.Range },
            DsModelFiles.Load(preset.Models.Acoustic).Config.FrameMs, preset.Prosody.SentencePauseMs));
    }
    if (lines.Count == 0)
    {
        return Fail("The script has no lines with saved takes. Render them in the app and save the script first.");
    }
    var path = Required(options, "out");
    DiffTTS.Core.Editing.UstxExport.Save(path, lines);
    Log.Information("Wrote {Path}: {Lines} line(s)", path, lines.Count);
    return 0;
}

static int RenderPhonemes(Dictionary<string, string> options)
{
    var acousticFiles = DsModelFiles.Load(Required(options, "acoustic"));
    var vocoderPath = options.GetValueOrDefault("vocoder") ?? DsVocoder.Locate(acousticFiles, options.GetValueOrDefault("deps"))
        ?? throw new InvalidOperationException("No vocoder found next to the acoustic dsconfig; pass --vocoder.");
    var variance = options.TryGetValue("variance", out var variancePath) ? new DsVariance(DsModelFiles.Load(variancePath)) : null;
    using var synth = new DsSynthesizer(new DsAcoustic(acousticFiles), new DsVocoder(vocoderPath), variance);

    var phonemes = Required(options, "phonemes").Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var durs = options.GetValueOrDefault("dur-ms", "120").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
    if (durs.Length != 1 && durs.Length != phonemes.Length)
    {
        throw new ArgumentException($"--dur-ms has {durs.Length} values for {phonemes.Length} phonemes.");
    }
    var phones = phonemes.Select((p, i) => (p, durs.Length == 1 ? durs[0] : durs[i])).ToList();
    var phrase = DsPhrase.FromMilliseconds(phones, synth.FrameMs, float.Parse(options.GetValueOrDefault("midi", "57"), CultureInfo.InvariantCulture));
    phrase.Speakers = SpeakerSelection.Same(options.GetValueOrDefault("speaker"));
    var samples = synth.Render(phrase, new DsRenderSettings { Steps = int.Parse(options.GetValueOrDefault("steps", "20"), CultureInfo.InvariantCulture) });
    Wav.WriteMono16(Required(options, "out"), samples, synth.SampleRate);
    return 0;
}

static Dictionary<string, LanguageVoices>? LanguageVoiceOptions(Dictionary<string, string> options, Dictionary<string, LanguageVoices>? existing)
{
    var result = existing is null ? new Dictionary<string, LanguageVoices>() : new Dictionary<string, LanguageVoices>(existing);
    foreach (var (key, value) in options)
    {
        var parts = key.Split('-');
        if (parts.Length == 2 && parts[0] is "rhythm" or "intonation")
        {
            var current = result.GetValueOrDefault(parts[1]) ?? new LanguageVoices(null);
            result[parts[1]] = parts[0] == "rhythm" ? current with { Rhythm = ParseTts(value) } : current with { Intonation = ParseTts(value) };
        }
    }
    return result.Count == 0 ? null : result;
}

static TtsVoice? ParseTts(string spec)
{
    if (spec == "ds")
    {
        return null;
    }
    var colon = spec.IndexOf(':', StringComparison.Ordinal);
    if (colon <= 0)
    {
        throw new ArgumentException($"TTS voice \"{spec}\" should look like engine:modelDir[#speaker].");
    }
    var model = spec[(colon + 1)..];
    var speaker = 0;
    string? named = null;
    var hash = model.LastIndexOf('#');
    if (hash > 0)
    {
        // A number picks a speaker id, anything else a named voice (qwen3).
        if (!int.TryParse(model[(hash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out speaker))
        {
            named = model[(hash + 1)..];
        }
        model = model[..hash];
    }
    var engine = spec[..colon];
    // VOICEVOX takes an engine URL (empty for the default), the others a model folder.
    return new TtsVoice { Engine = engine, Model = engine == VoicevoxRunReader.Engine ? model : Path.GetFullPath(model), Speaker = speaker, Voice = named };
}

static void DumpPhrase(TimedPhrase timed)
{
    var layout = timed.Layout;
    for (var w = 0; w < layout.Words.Count; w++)
    {
        var parts = Enumerable.Range(0, layout.Phonemes.Count).Where(i => layout.Phonemes[i].WordIndex == w)
            .Select(i => string.Create(CultureInfo.InvariantCulture, $"{layout.Phonemes[i].Symbol}:{timed.DurationsMs[i]:F0}"));
        var reading = layout.Words[w].Reading is { } r ? $" ({r})" : "";
        Console.WriteLine($"  {layout.Words[w].Text + reading,-18} [{layout.Words[w].Lang}] {string.Join(" ", parts)}");
    }
}

static void PrintIssues(IEnumerable<VoiceIssue> issues)
{
    foreach (var issue in issues)
    {
        Console.WriteLine($"  {issue}");
    }
}

static string? Full(string? path) => path is null ? null : Path.GetFullPath(path);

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
