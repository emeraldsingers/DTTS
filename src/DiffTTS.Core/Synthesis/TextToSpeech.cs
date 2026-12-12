using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Onnx;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;

namespace DiffTTS.Core.Synthesis;

/// <summary>TTS engine, aligner and pitch extractor shared by every voice; started on first use.</summary>
public sealed class ProsodyServices(ToolPaths paths) : IDisposable
{
    private TtsHostClient? tts;
    private TtsHostClient? qwen;
    private TtsHostClient? supertonic;
    private TtsHostClient? silero;
    private MfaAligner? aligner;
    private Rmvpe? rmvpe;
    private VoicevoxEngineHost? voicevox;
    private readonly Dictionary<string, IAlignerLexicon> maps = [];

    public ToolPaths Paths { get; } = paths;

    public TakeBuilder Takes() => new(ReaderFor);

    /// <summary>VOICEVOX times its own readings; every other engine is timed by MFA.</summary>
    private IRunReader ReaderFor(TtsVoice voice)
    {
        rmvpe ??= new Rmvpe(Paths.Rmvpe ?? throw new InvalidOperationException("rmvpe is not set in settings.json."));
        if (voice.Engine == VoicevoxRunReader.Engine)
        {
            Voicevox.EnsureRunning(voice.Model.Length > 0 ? voice.Model : VoicevoxUrl);
            return new VoicevoxRunReader(rmvpe, Lexicon, VoicevoxUrl);
        }
        aligner ??= new MfaAligner(Paths);
        return new MfaRunReader(HostFor(voice.Engine), aligner, rmvpe, Aligner);
    }

    /// <summary>Process that runs an engine: Qwen3-TTS has its own host, sherpa-onnx engines share the TTS host.</summary>
    public TtsHostClient HostFor(string engine)
    {
        if (engine == QwenEngine)
        {
            return qwen ??= new TtsHostClient(Paths.QwenHost!, "--runner", OnnxSessions.Runner.ToString().ToLowerInvariant(), "--device",
                OnnxSessions.GpuDeviceId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (engine == SupertonicEngine)
        {
            return supertonic ??= new TtsHostClient(Paths.SupertonicHost!, "--runner", OnnxSessions.Runner.ToString().ToLowerInvariant(), "--device",
                OnnxSessions.GpuDeviceId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (engine == TtsCatalog.SileroEngine)
        {
            return silero ??= StartSilero();
        }
        return tts ??= new TtsHostClient(Paths.TtsHost!);
    }

    public const string QwenEngine = "qwen3";
    public const string SupertonicEngine = "supertonic";

    /// <summary>Silero runs as a Python sidecar in its own conda environment (torch); the python of that environment is the host executable.</summary>
    private TtsHostClient StartSilero()
    {
        var python = Paths.SileroEnv is { } env ? Path.Combine(env, OperatingSystem.IsWindows() ? "python.exe" : "bin/python") : null;
        if (python is null || !File.Exists(python))
        {
            throw new FileNotFoundException("Silero is not installed. Install the \"Silero runtime\" component (deps install silero-runtime silero-v5-ru).");
        }
        return new TtsHostClient(python, "-I", Path.Combine(AppContext.BaseDirectory, "sidecars", "silero", "silero_server.py"));
    }

    /// <summary>Stops the Qwen3-TTS process, whose model holds video memory; it starts again the next time a take needs it.</summary>
    public void ReleaseGpuHosts()
    {
        qwen?.Dispose();
        qwen = null;
        supertonic?.Dispose();
        supertonic = null;
    }

    /// <summary>URL VOICEVOX voices without their own address talk to.</summary>
    public string VoicevoxUrl => Paths.Voicevox ?? VoicevoxRunReader.DefaultUrl;

    /// <summary>Starts the configured VOICEVOX engine when a voice needs it and nothing answers; stops it with these services.</summary>
    public VoicevoxEngineHost Voicevox => voicevox ??= new VoicevoxEngineHost(Paths.VoicevoxEngine);

    /// <summary>Styles of the VOICEVOX engine, starting it first when it is not running.</summary>
    public Task<IReadOnlyList<VoicevoxStyle>> VoicevoxStylesAsync(string? url = null, CancellationToken ct = default) => Voicevox.StylesAsync(url ?? VoicevoxUrl, ct);

    public IReadOnlyList<VoicevoxStyle> VoicevoxStyles(string? url = null) => VoicevoxStylesAsync(url).GetAwaiter().GetResult();

    /// <summary>G2P set of the voice being rendered, needed by readers that phonemize the TTS reading themselves.</summary>
    public G2p.G2pSet? Lexicon { get; set; }

    public LanguageAligner Aligner(string language)
    {
        var model = Paths.MfaAcoustic.GetValueOrDefault(language) ?? throw new InvalidOperationException($"No MFA acoustic model for language \"{language}\" in settings.json (mfaAcoustic).");
        return new LanguageAligner(model, PhoneMap(language));
    }

    /// <summary>Aligner lexicon of a language: rules from pinyin for Mandarin, a phoneme table otherwise.</summary>
    public IAlignerLexicon PhoneMap(string language)
    {
        if (!maps.TryGetValue(language, out var map))
        {
            var path = Path.Combine(Paths.AlignerTables!, $"mfa-{language}.tsv");
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"No aligner phoneme table for \"{language}\": {path}");
            }
            map = language == "zh" ? new MandarinAlignerLexicon(path) : AlignerPhoneMap.Load(path);
            maps[language] = map;
        }
        return map;
    }

    public void Dispose()
    {
        tts?.Dispose();
        qwen?.Dispose();
        supertonic?.Dispose();
        silero?.Dispose();
        aligner?.Dispose();
        rmvpe?.Dispose();
        voicevox?.Dispose();
    }
}

/// <summary>Rendered sentences joined in one buffer; <see cref="StartsMs"/> is where each sentence's phoneme timeline (after its head padding) starts.</summary>
public sealed record PhraseAudio(float[] Samples, IReadOnlyList<double> StartsMs, IReadOnlyList<IReadOnlyDictionary<string, float[]>>? RealCurves = null);

/// <summary>A loaded preset that turns text into audio, with prosody from DiffSinger models or from TTS voices.</summary>
public sealed class TextToSpeech : IDisposable
{
    private readonly ProsodyServices? services;

    private readonly Dictionary<(string Lang, string? Profile), G2pSet> g2ps = [];
    private VoicePreset preset;

    public TextToSpeech(VoicePreset preset, ProsodyServices? services = null)
    {
        this.preset = preset;
        this.services = services;
        Voice = DsVoice.Load(preset.Models.ToSpec(), services?.Paths.OpenUtauDependencies, services?.Paths.FallbackVocoder);
        CheckProsody(preset);
    }

    /// <summary>
    /// Settings used by the next render. Can be swapped for a preset with the same models (other speaker, language, prosody or render settings)
    /// without reloading the models.
    /// </summary>
    public VoicePreset Preset
    {
        get => preset;
        set
        {
            if (value.Models != preset.Models)
            {
                throw new ArgumentException($"Preset {value.Name} uses other models than the loaded voice {preset.Name}.", nameof(value));
            }
            CheckProsody(value);
            preset = value;
        }
    }

    public DsVoice Voice { get; }

    /// <summary>G2P for the preset's main language; built once per language and profile.</summary>
    public G2pSet G2p
    {
        get
        {
            var key = (preset.Language, preset.G2pProfile);
            if (!g2ps.TryGetValue(key, out var set))
            {
                var (language, profile) = key;
                set = new G2pSet(language, lang => Voice.CreateG2p(
                    lang == language && profile is not null ? LanguageProfiles.ByName(profile) : LanguageProfiles.ForLanguage(lang)));
                g2ps[key] = set;
            }
            if (services is not null)
            {
                services.Lexicon = set;
            }
            return set;
        }
    }

    /// <summary>Languages the acoustic model was trained on; a model without a language table speaks the preset's language.</summary>
    public IReadOnlyCollection<string> Languages => Voice.Synthesizer.Acoustic.Files.Languages.Count > 0 ? [.. Voice.Synthesizer.Acoustic.Files.Languages.Keys] : [preset.Language];

    public int SampleRate => Voice.Synthesizer.SampleRate;

    private void CheckProsody(VoicePreset value)
    {
        if ((value.Prosody.Rhythm is not null || value.Prosody.Intonation is not null) && services is null)
        {
            throw new InvalidOperationException($"Voice {value.Name} borrows prosody from a TTS voice; prosody services are required.");
        }
    }

    public IReadOnlyList<PhraseLayout> Layout(string text) => [.. TextSplitter.Split(text).Select(s => PhraseLayout.Build(s, G2p))];

    /// <summary>Timing (and pitch, with a TTS intonation voice) for one sentence. May return a layout with pauses moved to where the TTS paused.</summary>
    public TimedPhrase Time(PhraseLayout layout, int sentenceIndex = 0)
    {
        var prosody = Preset.Prosody;
        var settings = prosody.ToDsOnlySettings();
        var durSpeaker = Preset.Speakers.For(ModelRole.Dur);
        if (prosody.Rhythm is not null)
        {
            var takes = services!.Takes();
            var rhythm = takes.Take(layout, (run, r) => prosody.RhythmForRun(sentenceIndex, run, r.Lang)!);
            layout = PhraseLayout.FromWords(ProsodyTransfer.MatchPauses(layout, rhythm), G2p, layout.EndMark);
            var sameVoices = ProsodyTransfer.LanguageRuns(layout).Select((r, i) => prosody.IntonationForRun(sentenceIndex, i, r.Lang) == prosody.RhythmForRun(sentenceIndex, i, r.Lang)).All(same => same);
            var pitch = sameVoices ? rhythm : takes.Take(layout, (run, r) => prosody.IntonationForRun(sentenceIndex, run, r.Lang)!);
            return TtsProsody.Time(layout, rhythm, pitch, prosody.DurationMode, Voice.Duration, settings, durSpeaker);
        }
        var dur = Voice.Duration ?? throw new InvalidOperationException($"Voice {Preset.Name} has no duration model and no TTS rhythm voice.");
        var timed = DsOnlyProsody.Time(layout, dur, settings, durSpeaker);
        if (prosody.Intonation is not null)
        {
            var take = services!.Takes().Take(layout, (run, r) => prosody.IntonationForRun(sentenceIndex, run, r.Lang)!);
            timed = timed with { Pitch = ProsodyTransfer.Anchor(ProsodyTransfer.Spans(layout, take), take.F0) };
        }
        return timed;
    }

    public float[] Render(TimedPhrase timed) => RenderPhrase(timed).Samples;

    public RenderedPhrase RenderPhrase(TimedPhrase timed) =>
        PhraseRenderer.RenderWithCurves(timed, Voice, Preset.Speakers, Preset.Render.ToSettings(), Preset.Prosody.ToPitchSettings(), PhraseRenderer.ColorMapFor(timed, ColorSpeaker));

    /// <summary>The speaker of every model for a voice color of this voice (names as in subbanks), matched like the line's own color.</summary>
    public SpeakerSelection ColorSpeaker(string name) => SpeakerMatcher.Match(Preset.Models, name).Selection;

    /// <summary>Times every sentence of the text once; the result can be edited and rendered any number of times with <see cref="Render(IReadOnlyList{TimedPhrase})"/>.</summary>
    public IReadOnlyList<TimedPhrase> Take(string text, Action<LaidWord>? onUnknownWord = null)
    {
        var phrases = new List<TimedPhrase>();
        var sentence = 0;
        foreach (var layout in Layout(text))
        {
            foreach (var word in layout.Words.Where(w => w.Rejected.Length > 0 || w.Phonemes.Length == 0))
            {
                onUnknownWord?.Invoke(word);
            }
            phrases.Add(Time(layout, sentence++));
        }
        return phrases;
    }

    /// <summary>Times one sentence of the text again (for example after a TTS voice was picked for one of its runs), leaving the others alone.</summary>
    public TimedPhrase TakeSentence(string text, int sentenceIndex)
    {
        var layouts = Layout(text);
        return sentenceIndex >= 0 && sentenceIndex < layouts.Count
            ? Time(layouts[sentenceIndex], sentenceIndex)
            : throw new ArgumentOutOfRangeException(nameof(sentenceIndex), sentenceIndex, "The text has no such sentence.");
    }

    /// <summary>Renders timed sentences and joins them with the preset's sentence pause.</summary>
    public PhraseAudio Render(IReadOnlyList<TimedPhrase> phrases, Func<TimedPhrase, RenderedPhrase>? render = null)
    {
        render ??= RenderPhrase;
        var gap = new float[(int)(SampleRate * Preset.Prosody.SentencePauseMs / 1000)];
        var headMs = DsPhrase.HeadFrames * Voice.Synthesizer.FrameMs;
        var audio = new List<float>();
        var starts = new List<double>();
        var real = new List<IReadOnlyDictionary<string, float[]>>();
        foreach (var timed in phrases)
        {
            if (audio.Count > 0)
            {
                audio.AddRange(gap);
            }
            starts.Add(audio.Count * 1000.0 / SampleRate + headMs);
            var rendered = render(timed);
            audio.AddRange(rendered.Samples);
            real.Add(rendered.RealCurves);
        }
        return new PhraseAudio([.. audio], starts, real);
    }

    /// <summary>Times and renders every sentence of the text.</summary>
    public float[] Render(string text, Action<LaidWord>? onUnknownWord = null) => Render(Take(text, onUnknownWord)).Samples;

    public void Dispose() => Voice.Dispose();
}
