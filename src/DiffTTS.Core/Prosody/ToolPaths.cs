using System.Text.Json;

namespace DiffTTS.Core.Prosody;

/// <summary>Where external tools and models live. Stored as settings.json in DIFFTTS_HOME (or next to the executable); relative paths are relative to that folder.</summary>
public sealed record ToolPaths
{
    /// <summary>TTS host executable (sherpa-onnx engines). Default: tts-host/difftts-tts-host next to the executable.</summary>
    public string? TtsHost { get; init; }

    /// <summary>Qwen3-TTS host executable. Default: qwen-host/difftts-qwen-host next to the executable.</summary>
    public string? QwenHost { get; init; }

    /// <summary>Supertonic host executable. Default: supertonic-host/difftts-supertonic-host next to the executable.</summary>
    public string? SupertonicHost { get; init; }

    /// <summary>Folder of the micromamba/conda environment with montreal-forced-aligner.</summary>
    public string? MfaEnv { get; init; }

    /// <summary>MFA_ROOT_DIR (pretrained models, temp files).</summary>
    public string? MfaRoot { get; init; }

    /// <summary>MFA acoustic model zip per language code.</summary>
    public Dictionary<string, string> MfaAcoustic { get; init; } = [];

    /// <summary>Folder of the conda environment with torch that runs the Silero sidecar.</summary>
    public string? SileroEnv { get; init; }

    public string? Rmvpe { get; init; }

    /// <summary>Folders whose subfolders are TTS models (Piper, Kokoro, Qwen3-TTS), listed as prosody sources in the app.</summary>
    public List<string> TtsModels { get; init; } = [];

    /// <summary>VOICEVOX engine URL; null means the default local port.</summary>
    public string? Voicevox { get; init; }

    /// <summary>VOICEVOX engine executable (run / run.exe). Started on demand when the URL does not answer.</summary>
    public string? VoicevoxEngine { get; init; }

    /// <summary>Folder with mfa-&lt;lang&gt;.tsv phoneme tables. Default: data/aligners next to the executable.</summary>
    public string? AlignerTables { get; init; }

    /// <summary>OpenUtau Dependencies folder for named vocoders.</summary>
    public string? OpenUtauDependencies { get; init; }

    /// <summary>vocoder.yaml of the vocoder used for banks that bring none (the pc_nsf_hifigan component).</summary>
    public string? FallbackVocoder { get; init; }

    public static string Home => Environment.GetEnvironmentVariable("DIFFTTS_HOME") ?? AppContext.BaseDirectory;

    public static ToolPaths Load() => Load(Home);

    /// <summary>Settings of the given home folder; relative paths are resolved against it.</summary>
    public static ToolPaths Load(string home)
    {
        var path = Path.Combine(home, "settings.json");
        var paths = File.Exists(path) ? JsonSerializer.Deserialize<ToolPaths>(File.ReadAllText(path), Voices.VoicePreset.JsonOptions) ?? new ToolPaths() : new ToolPaths();
        return paths.Resolved(home);
    }

    public void Save()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Path.Combine(Home, "settings.json"), JsonSerializer.Serialize(this, Voices.VoicePreset.JsonOptions));
    }

    private ToolPaths Resolved(string home)
    {
        string? Full(string? p) => p is null ? null : Path.GetFullPath(p, home);
        return this with
        {
            TtsHost = Full(TtsHost) ?? Path.Combine(AppContext.BaseDirectory, "tts-host", OperatingSystem.IsWindows() ? "difftts-tts-host.exe" : "difftts-tts-host"),
            QwenHost = Full(QwenHost) ?? Path.Combine(AppContext.BaseDirectory, "qwen-host", OperatingSystem.IsWindows() ? "difftts-qwen-host.exe" : "difftts-qwen-host"),
            SupertonicHost = Full(SupertonicHost) ?? Path.Combine(AppContext.BaseDirectory, "supertonic-host", OperatingSystem.IsWindows() ? "difftts-supertonic-host.exe" : "difftts-supertonic-host"),
            MfaEnv = Full(MfaEnv),
            MfaRoot = Full(MfaRoot),
            MfaAcoustic = MfaAcoustic.ToDictionary(kv => kv.Key, kv => Full(kv.Value)!),
            SileroEnv = Full(SileroEnv),
            Rmvpe = Full(Rmvpe),
            VoicevoxEngine = Full(VoicevoxEngine),
            TtsModels = [.. TtsModels.Select(p => Full(p)!)],
            AlignerTables = Full(AlignerTables) ?? Path.Combine(AppContext.BaseDirectory, "data", "aligners"),
            OpenUtauDependencies = Full(OpenUtauDependencies),
            FallbackVocoder = Full(FallbackVocoder),
        };
    }
}
