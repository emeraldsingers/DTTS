using System.Text.Json;
using DiffTTS.Core.Onnx;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Voices;

namespace DiffTTS.App.Services;

/// <summary>Which side of the script a side panel sits on.</summary>
public enum PanelSide
{
    Left,
    Right,
}

public enum AppTheme
{
    Dark,
    Light,
}

/// <summary>Language of the interface; Auto follows the operating system.</summary>
public enum AppLanguage
{
    Auto,
    Ru,
    En,
    Uk,
}

/// <summary>Preferences of the app, stored as app.json in DIFFTTS_HOME.</summary>
public sealed record AppSettings
{
    public OnnxRunner Runner { get; init; } = OnnxSessions.AvailableRunners.Contains(OnnxRunner.Cuda) ? OnnxRunner.Cuda : OnnxRunner.Cpu;
    public int GpuDevice { get; init; }

    /// <summary>Acoustic diffusion steps for lines that do not set their own.</summary>
    public int Steps { get; init; } = 20;

    public double Depth { get; init; } = 1.0;
    public AppTheme Theme { get; init; } = AppTheme.Dark;
    public AppLanguage Language { get; init; } = AppLanguage.Auto;

    /// <summary>Voice rail (voices and the portrait of the selected line's voice).</summary>
    public PanelSide RailSide { get; init; } = PanelSide.Left;

    public PanelSide InspectorSide { get; init; } = PanelSide.Right;
    public bool ShowPortrait { get; init; } = true;
    public double EditorHeight { get; init; } = 280;

    /// <summary>The voice color canvas at the bottom of the editor: shown or hidden, and its height (0 fits every color).</summary>
    public bool ShowColorLane { get; init; } = true;

    public double ColorLaneHeight { get; init; }
    public string? LastScript { get; init; }

    /// <summary>Ask GitHub for a newer release when the app starts.</summary>
    public bool CheckUpdates { get; init; } = true;

    /// <summary>Also offer prereleases (betas).</summary>
    public bool UpdatePrereleases { get; init; }

    private static string FilePath => Path.Combine(ToolPaths.Home, "app.json");

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), VoicePreset.JsonOptions) ?? new AppSettings() : new AppSettings();
        }
        catch (JsonException e)
        {
            Serilog.Log.Warning(e, "Could not read {Path}, using defaults", FilePath);
            return new AppSettings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(ToolPaths.Home);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, VoicePreset.JsonOptions));
    }
}
