using DiffTTS.Core.Onnx;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;
using Serilog;

namespace DiffTTS.App.Services;

/// <summary>Rendered audio of one line.</summary>
public sealed record LineAudio(float[] Samples, int SampleRate)
{
    public double Seconds => Samples.Length / (double)SampleRate;
}

/// <summary>
/// Loads voices on demand and renders lines one at a time on a background thread (ONNX sessions and the TTS hosts are shared and not reentrant).
/// </summary>
public sealed class RenderEngine : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, TextToSpeech> voices = new(StringComparer.Ordinal);
    private ProsodyServices services;

    public RenderEngine(AppSettings settings)
    {
        Paths = ToolPaths.Load();
        Apply(settings);
        services = new ProsodyServices(Paths);
        Catalog = TtsCatalog.Scan(Paths.TtsModels);
    }

    public ToolPaths Paths { get; }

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

    /// <summary>Uses the runner and render settings from now on; loaded voices are dropped when the runner changes.</summary>
    public void Apply(AppSettings settings)
    {
        var runner = OnnxSessions.AvailableRunners.Contains(settings.Runner) ? settings.Runner : OnnxRunner.Cpu;
        if (runner == OnnxSessions.Runner && settings.GpuDevice == OnnxSessions.GpuDeviceId)
        {
            return;
        }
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

    public Task<LineAudio> RenderAsync(VoicePreset preset, LineSettings line, string text) => Locked(() =>
    {
        if (line.Prosody is { Engine: VoicevoxRunReader.Engine } voice && Catalog.All(e => e.Voice != voice))
        {
            AddVoicevox();
        }
        var tts = Voice(preset);
        tts.Preset = line.Apply(preset, text, tts.Languages, Catalog);
        Log.Information("Rendering \"{Text}\" with {Voice} ({Language}, prosody {Prosody})", text, preset.Name, tts.Preset.Language, line.Prosody?.Label ?? "DiffSinger");
        return new LineAudio(tts.Render(text, w => Log.Warning("Word {Word}: unsupported phonemes [{Rejected}]", w.Text, string.Join(" ", w.Rejected))), tts.SampleRate);
    });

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
        try
        {
            return await Task.Run(work).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        foreach (var voice in voices.Values)
        {
            voice.Dispose();
        }
        services.Dispose();
        gate.Dispose();
    }
}
