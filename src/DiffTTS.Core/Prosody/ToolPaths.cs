using System.Text.Json;

namespace DiffTTS.Core.Prosody;

/// <summary>Where external tools and models live. Stored as settings.json in DIFFTTS_HOME (or next to the executable); relative paths are relative to that folder.</summary>
public sealed record ToolPaths
{
    /// <summary>TTS host executable (sherpa-onnx engines). Default: tts-host/difftts-tts-host next to the executable.</summary>
    public string? TtsHost { get; init; }

    /// <summary>Qwen3-TTS host executable. Default: qwen-host/difftts-qwen-host next to the executable.</summary>
    public string? QwenHost { get; init; }

    /// <summary>Folder of the micromamba/conda environment with montreal-forced-aligner.</summary>
    public string? MfaEnv { get; init; }

    /// <summary>MFA_ROOT_DIR (pretrained models, temp files).</summary>
    public string? MfaRoot { get; init; }

    /// <summary>MFA acoustic model zip per language code.</summary>
    public Dictionary<string, string> MfaAcoustic { get; init; } = [];

    public string? Rmvpe { get; init; }

    /// <summary>Folders whose subfolders are TTS models (Piper, Kokoro, Qwen3-TTS), listed as prosody sources in the app.</summary>
    public List<string> TtsModels { get; init; } = [];

    /// <summary>VOICEVOX engine URL; null means the default local port.</summary>
    public string? Voicevox { get; init; }

    /// <summary>Folder with mfa-&lt;lang&gt;.tsv phoneme tables. Default: data/aligners next to the executable.</summary>
    public string? AlignerTables { get; init; }

    /// <summary>OpenUtau Dependencies folder for named vocoders.</summary>
    public string? OpenUtauDependencies { get; init; }

    public static string Home => Environment.GetEnvironmentVariable("DIFFTTS_HOME") ?? AppContext.BaseDirectory;

    public static ToolPaths Load()
    {
        var path = Path.Combine(Home, "settings.json");
        var paths = File.Exists(path) ? JsonSerializer.Deserialize<ToolPaths>(File.ReadAllText(path), Voices.VoicePreset.JsonOptions) ?? new ToolPaths() : new ToolPaths();
        return paths.Resolved();
    }

    public void Save()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Path.Combine(Home, "settings.json"), JsonSerializer.Serialize(this, Voices.VoicePreset.JsonOptions));
    }

    private ToolPaths Resolved()
    {
        string? Full(string? p) => p is null ? null : Path.GetFullPath(p, Home);
        return this with
        {
            TtsHost = Full(TtsHost) ?? Path.Combine(AppContext.BaseDirectory, "tts-host", OperatingSystem.IsWindows() ? "difftts-tts-host.exe" : "difftts-tts-host"),
            QwenHost = Full(QwenHost) ?? Path.Combine(AppContext.BaseDirectory, "qwen-host", OperatingSystem.IsWindows() ? "difftts-qwen-host.exe" : "difftts-qwen-host"),
            MfaEnv = Full(MfaEnv),
            MfaRoot = Full(MfaRoot),
            MfaAcoustic = MfaAcoustic.ToDictionary(kv => kv.Key, kv => Full(kv.Value)!),
            Rmvpe = Full(Rmvpe),
            TtsModels = [.. TtsModels.Select(p => Full(p)!)],
            AlignerTables = Full(AlignerTables) ?? Path.Combine(AppContext.BaseDirectory, "data", "aligners"),
            OpenUtauDependencies = Full(OpenUtauDependencies),
        };
    }
}
