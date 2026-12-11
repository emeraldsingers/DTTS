using System.Text.Json;
using DiffTTS.Core.Onnx;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Voices;

namespace DiffTTS.App.Services;

/// <summary>Where a side panel sits in the main window.</summary>
public enum PanelSide
{
    Left,
    Right,
    Hidden,
}

/// <summary>Preferences of the app, stored as app.json in DIFFTTS_HOME.</summary>
public sealed record AppSettings
{
    public OnnxRunner Runner { get; init; } = OnnxSessions.AvailableRunners.Contains(OnnxRunner.Cuda) ? OnnxRunner.Cuda : OnnxRunner.Cpu;
    public int GpuDevice { get; init; }

    /// <summary>Acoustic diffusion steps for lines that do not set their own.</summary>
    public int Steps { get; init; } = 20;

    public double Depth { get; init; } = 1.0;
    public PanelSide ParametersSide { get; init; } = PanelSide.Right;
    public PanelSide PortraitSide { get; init; } = PanelSide.Left;
    public string? LastScript { get; init; }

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
