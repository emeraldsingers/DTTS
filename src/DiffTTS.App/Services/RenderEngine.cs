using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Editing;
using DiffTTS.Core.Onnx;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;
using Serilog;

namespace DiffTTS.App.Services;

/// <summary>Rendered audio of one line; <see cref="StartsMs"/> is where each sentence's phoneme timeline starts in it.</summary>
/// <summary>Where one sentence of a line stands in a render: waiting, being synthesized, or done.</summary>
public enum PhraseState
{
    Pending,
    Rendering,
    Done,
}

public sealed record LineAudio(float[] Samples, int SampleRate, IReadOnlyList<double>? StartsMs = null, IReadOnlyList<IReadOnlyDictionary<string, float[]>>? RealCurves = null)
{
    public double Seconds => Samples.Length / (double)SampleRate;
}

/// <summary>
/// Timings of a line's sentences (with any edits). <see cref="PitchShift"/> is the shift of the line when the take was made;
/// <see cref="FrameMs"/> and <see cref="GapMs"/> place the sentences on a time line.
/// </summary>
public sealed record LineTake(IReadOnlyList<TimedPhrase> Phrases, float PitchShift, double FrameMs, double GapMs)
{
    /// <summary>Start of each sentence's phoneme time line, from the start of the line's audio.</summary>
    public IReadOnlyList<double> Starts()
    {
        var starts = new List<double>();
        var at = 0.0;
        foreach (var phrase in Phrases)
        {
            starts.Add(at + DsPhrase.HeadFrames * FrameMs);
            at += (DsPhrase.HeadFrames + DsPhrase.TailFrames) * FrameMs + phrase.DurationsMs.Sum() + GapMs;
        }
        return starts;
    }
}

/// <summary>
/// Loads voices on demand and renders lines one at a time on a background thread (ONNX sessions and the TTS hosts are shared and not reentrant).
/// </summary>
public sealed class RenderEngine : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, TextToSpeech> voices = new(StringComparer.Ordinal);
    private ProsodyServices services;
    private readonly Timer idle;

    /// <summary>The Qwen3-TTS process is stopped after this long without work, to give its video memory back to the DiffSinger voice.</summary>
    private static readonly TimeSpan HostIdle = TimeSpan.FromSeconds(90);

    public RenderEngine(AppSettings settings)
    {
        Paths = ToolPaths.Load();
        Apply(settings);
        services = new ProsodyServices(Paths);
        idle = new Timer(_ => ReleaseIdleHosts());
        Catalog = TtsCatalog.Scan(Paths.TtsModels);
    }

    public ToolPaths Paths { get; private set; }

    /// <summary>TTS voices that can lead a line's prosody.</summary>
    public IReadOnlyList<TtsCatalogEntry> Catalog { get; private set; }

    /// <summary>Adds VOICEVOX styles when the engine answers; slow when it does not, so call it off the UI thread.</summary>
    public IReadOnlyList<TtsCatalogEntry> AddVoicevox()
    {
        var url = Paths.Voicevox ?? VoicevoxRunReader.DefaultUrl;
        try
        {
            var styles = VoicevoxRunReader.Styles(url);
            var entries = styles.Select(s => new TtsCatalogEntry($"VOICEVOX {s.Name}", new TtsVoice { Engine = VoicevoxRunReader.Engine, Model = url, Speaker = s.Id }, ["ja"])).ToList();
            Catalog = [.. Catalog.Where(e => e.Voice.Engine != VoicevoxRunReader.Engine), .. entries];
            return entries;
        }
        catch (Exception e) when (e is HttpRequestException or AggregateException or TaskCanceledException)
        {
            Log.Information("VOICEVOX is not running at {Url}", url);
            return [];
        }
    }

    /// <summary>Reads settings.json again after components were installed; loaded voices stay, the TTS hosts restart with the new paths.</summary>
    public void ReloadTools()
    {
        gate.Wait();
        try
        {
            Paths = ToolPaths.Load();
            services.Dispose();
            services = new ProsodyServices(Paths);
            Catalog = TtsCatalog.Scan(Paths.TtsModels);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Uses the runner and render settings from now on; loaded voices are dropped when the runner changes.</summary>
    public void Apply(AppSettings settings)
    {
        var runner = OnnxSessions.AvailableRunners.Contains(settings.Runner) ? settings.Runner : OnnxRunner.Cpu;
        if (runner == OnnxSessions.Runner && settings.GpuDevice == OnnxSessions.GpuDeviceId)
        {
            return;
        }
        lowMemory = Environment.GetEnvironmentVariable("DIFFTTS_LOW_MEMORY") == "1";
        gate.Wait();
        try
        {
            OnnxSessions.Runner = runner;
            OnnxSessions.GpuDeviceId = settings.GpuDevice;
            foreach (var voice in voices.Values)
            {
                voice.Dispose();
            }
            voices.Clear();
            if (services is not null)
            {
                services.Dispose();
                services = new ProsodyServices(Paths);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Languages a voice speaks; loads the voice.</summary>
    public async Task<IReadOnlyCollection<string>> LanguagesAsync(VoicePreset preset) => await Locked(() => Voice(preset).Languages).ConfigureAwait(false);

    /// <summary>Times the sentences of a line with its prosody source: this is the TTS take, kept until text, voice, source, language or speed change.</summary>
    public Task<LineTake> TakeAsync(VoicePreset preset, LineSettings line, string text) => Locked(() => lowMemory ? TimeLowMemory(preset, line, text) : TimeOrFallBack(preset, line, text));

    /// <summary>Set after video memory ran out once: takes then run one stage at a time (TTS process first, DiffSinger after it is gone).</summary>
    private bool lowMemory = Environment.GetEnvironmentVariable("DIFFTTS_LOW_MEMORY") == "1";

    private LineTake TimeOrFallBack(VoicePreset preset, LineSettings line, string text)
    {
        try
        {
            return TimeOnce(preset, line, text);
        }
        catch (Exception e) when (OnnxSessions.Runner != OnnxRunner.Cpu && IsOutOfMemory(e))
        {
            Log.Warning("Out of video memory while timing ({Message}); taking one stage at a time from now on", e.Message.Split('\n')[0]);
            lowMemory = true;
            return TimeLowMemory(preset, line, text);
        }
    }

    /// <summary>
    /// Loads the TTS process alone on the GPU, takes the text with the DiffSinger models on the CPU, then unloads the TTS process,
    /// so video memory never holds both. The next render loads the DiffSinger voice on the GPU.
    /// </summary>
    private LineTake TimeLowMemory(VoicePreset preset, LineSettings line, string text)
    {
        DropVoices();
        services.ReleaseGpuHosts();
        GC.Collect();
        var runner = OnnxSessions.Runner;
        try
        {
            if (line.Prosody is { Engine: ProsodyServices.QwenEngine })
            {
                // The process reads the runner when it starts.
                services.HostFor(ProsodyServices.QwenEngine);
            }
            OnnxSessions.Runner = OnnxRunner.Cpu;
            if (line.Prosody is { Engine: VoicevoxRunReader.Engine } voice && Catalog.All(e => e.Voice != voice))
            {
                AddVoicevox();
            }
            using var tts = new TextToSpeech(preset, services);
            tts.Preset = line.Apply(preset, text, tts.Languages, Catalog);
            Log.Information("Timing \"{Text}\" in low-memory mode with {Voice}", text, preset.Name);
            var phrases = tts.Take(text, w => Log.Warning("Word {Word}: unsupported phonemes [{Rejected}]", w.Text, string.Join(" ", w.Rejected)));
            return Take(tts, phrases, line.PitchShift);
        }
        finally
        {
            OnnxSessions.Runner = runner;
            services.ReleaseGpuHosts();
        }
    }

    private void DropVoices()
    {
        foreach (var voice in voices.Values)
        {
            voice.Dispose();
        }
        voices.Clear();
    }

    private readonly Dictionary<string, RenderedPhrase> phraseCache = [];
    private readonly Queue<string> phraseOrder = new();

    private LineTake TimeOnce(VoicePreset preset, LineSettings line, string text)
    {
        var tts = Prepare(preset, line, text);
        Log.Information("Timing \"{Text}\" with {Voice} ({Language}, prosody {Prosody})", text, preset.Name, tts.Preset.Language, line.Prosody?.Label ?? "DiffSinger");
        var phrases = tts.Take(text, w => Log.Warning("Word {Word}: unsupported phonemes [{Rejected}]", w.Text, string.Join(" ", w.Rejected)));
        return Take(tts, phrases, line.PitchShift);
    }

    /// <summary>Times one sentence of the line again (after a voice was picked for one of its runs) without touching the rest.</summary>
    public Task<TimedPhrase> RetakeSentenceAsync(VoicePreset preset, LineSettings line, string text, int sentence) => Locked(() =>
    {
        var tts = Prepare(preset, line, text);
        return tts.TakeSentence(text, sentence);
    });

    /// <summary>Takes saved in a script, checked against the voice's dictionary.</summary>
    public Task<LineTake> RestoreAsync(VoicePreset preset, LineSettings line, string text, IReadOnlyList<ProjectPhrase> saved, float pitchShift) => Locked(() =>
    {
        var tts = Prepare(preset, line, text);
        var g2p = tts.G2p;
        return Take(tts, [.. saved.Select(p => p.ToTimed(g2p))], pitchShift);
    });

    /// <summary>Renders a take with the line's current pitch, range, color and steps; the TTS is not asked again.</summary>
    public Task<LineAudio> RenderAsync(VoicePreset preset, LineSettings line, string text, LineTake take, Action<int, PhraseState>? progress = null) => Locked(() => FreeingMemory(() =>
    {
        var tts = Prepare(preset, line, text);
        Log.Information("Rendering \"{Text}\" with {Voice} (steps {Steps})", text, preset.Name, tts.Preset.Render.Steps);
        // Only phrases that changed are rendered again: DiffSinger's diffusion and variance prediction are random, so rendering the others anew would change them too.
        var context = System.Text.Json.JsonSerializer.Serialize(new { preset.Name, Render = tts.Preset.Render, Line = line with { Volume = 1, PauseAfterMs = 0, Prosody = null, RunVoices = null, Language = null, Speed = 1 } }, Core.Voices.VoicePreset.JsonOptions);
        var done = 0;
        var audio = tts.Render([.. take.Phrases.Select(p => p.Shifted(line.PitchShift - take.PitchShift))], timed =>
        {
            var index = done++;
            progress?.Invoke(index, PhraseState.Rendering);
            var key = context + ProjectPhrase.From(timed).Key();
            if (phraseCache.TryGetValue(key, out var rendered))
            {
                Log.Information("Reused the render of an unchanged phrase");
            }
            else
            {
                rendered = tts.RenderPhrase(timed);
                phraseCache[key] = rendered;
                phraseOrder.Enqueue(key);
                while (phraseOrder.Count > 48)
                {
                    phraseCache.Remove(phraseOrder.Dequeue());
                }
            }
            progress?.Invoke(index, PhraseState.Done);
            return rendered;
        });
        return new LineAudio(audio.Samples, tts.SampleRate, audio.StartsMs, audio.RealCurves);
    }));

    /// <summary>
    /// Runs a render; when video memory runs out, unloads every voice and the Qwen3-TTS process and tries once more.
    /// </summary>
    private T FreeingMemory<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception e) when (OnnxSessions.Runner != OnnxRunner.Cpu && IsOutOfMemory(e))
        {
            Log.Warning("Out of video memory ({Message}); unloading the voices and TTS processes and retrying", e.Message.Split('\n')[0]);
            lowMemory = true;
            DropVoices();
            services.ReleaseGpuHosts();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return work();
        }
    }

    private static bool IsOutOfMemory(Exception e) =>
        e.Message.Contains("allocate memory", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
        || e.Message.Contains("OOM", StringComparison.Ordinal) || e.Message.Contains("bfc_arena", StringComparison.Ordinal);

    private void ReleaseIdleHosts()
    {
        if (OnnxSessions.Runner == OnnxRunner.Cpu || !gate.Wait(0))
        {
            return;
        }
        try
        {
            Log.Information("Stopping idle TTS processes to free video memory");
            services.ReleaseGpuHosts();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Runs work that needs the loaded voice set up for a line (phoneme edits, symbol lists).</summary>
    public Task<T> WithVoiceAsync<T>(VoicePreset preset, LineSettings line, string text, Func<TextToSpeech, T> work) => Locked(() => work(Prepare(preset, line, text)));

    private static LineTake Take(TextToSpeech tts, IReadOnlyList<TimedPhrase> phrases, float pitchShift) =>
        new(phrases, pitchShift, tts.Voice.Synthesizer.FrameMs, tts.Preset.Prosody.SentencePauseMs);

    private TextToSpeech Prepare(VoicePreset preset, LineSettings line, string text)
    {
        if (line.Prosody is { Engine: VoicevoxRunReader.Engine } voice && Catalog.All(e => e.Voice != voice))
        {
            AddVoicevox();
        }
        var tts = Voice(preset);
        tts.Preset = line.Apply(preset, text, tts.Languages, Catalog);
        return tts;
    }

    private TextToSpeech Voice(VoicePreset preset)
    {
        if (!voices.TryGetValue(preset.Name, out var tts) || tts.Preset.Models != preset.Models)
        {
            tts?.Dispose();
            if (OnnxSessions.Runner != OnnxRunner.Cpu)
            {
                // Video memory holds one DiffSinger voice next to a TTS host (8 GB fits one voice plus Qwen3-TTS 0.6B); others are reloaded when needed.
                foreach (var other in voices.Values.Where(v => v != tts))
                {
                    other.Dispose();
                }
                voices.Clear();
            }
            tts = new TextToSpeech(preset, services);
            voices[preset.Name] = tts;
        }
        return tts;
    }

    private async Task<T> Locked<T>(Func<T> work)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        idle.Change(Timeout.Infinite, Timeout.Infinite);
        try
        {
            return await Task.Run(work).ConfigureAwait(false);
        }
        finally
        {
            idle.Change(HostIdle, Timeout.InfiniteTimeSpan);
            gate.Release();
        }
    }

    public void Dispose()
    {
        foreach (var voice in voices.Values)
        {
            voice.Dispose();
        }
        idle.Dispose();
        services.Dispose();
        gate.Dispose();
    }
}
