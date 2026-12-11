using Avalonia.Media.Imaging;
using DiffTTS.Core.Voices;
using Serilog;

namespace DiffTTS.App.ViewModels;

/// <summary>A voice color (subbank) of a singer; a null speaker keeps the preset's own.</summary>
public sealed record ColorItem(string Label, string? Speaker)
{
    public override string ToString() => Label;
}

/// <summary>A voice preset with what character.yaml says about its singer.</summary>
public sealed class VoiceItem
{
    public VoiceItem(VoicePreset preset)
    {
        Preset = preset;
        try
        {
            Singer = OpenUtauSinger.Info(SingerInfo.DirectoryOf(preset));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
        {
            Log.Warning(e, "Could not read character.yaml of {Voice}", preset.Name);
        }
        Icon = LoadBitmap(Singer?.Image);
        Portrait = LoadBitmap(Singer?.Portrait);
        var own = preset.Speakers.Acoustic;
        Colors = [.. (Singer?.Subbanks ?? []).Where(s => s.Suffix.Length > 0).Select(s => new ColorItem(s.Color, s.Suffix))];
        if (Colors.Count == 0)
        {
            Colors = [new ColorItem(own is null ? "-" : LastSegment(own), null)];
        }
        try
        {
            var languages = DiffTTS.Core.DiffSinger.DsModelFiles.Load(preset.Models.Acoustic).Languages.Keys.Order(StringComparer.Ordinal).ToList();
            Languages = languages.Count > 0 ? languages : [preset.Language];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
        {
            Log.Warning(e, "Could not read the models of {Voice}", preset.Name);
            Languages = [preset.Language];
        }
        DefaultColor = Colors.FirstOrDefault(c => c.Speaker is not null && own is not null && string.Equals(LastSegment(c.Speaker), LastSegment(own), StringComparison.OrdinalIgnoreCase)) ?? Colors[0];
    }

    public VoicePreset Preset { get; }
    public SingerInfo? Singer { get; }
    public string Name => Preset.Name;
    public string SingerName => Singer?.Name ?? "";
    public Bitmap? Icon { get; }
    public Bitmap? Portrait { get; }
    public double PortraitOpacity => Singer?.PortraitOpacity is > 0 and var o ? Math.Max(o, 0.35) : 1.0;
    public IReadOnlyList<ColorItem> Colors { get; }

    /// <summary>Languages of the acoustic model.</summary>
    public IReadOnlyList<string> Languages { get; }
    public ColorItem DefaultColor { get; }

    public override string ToString() => Name;

    private static string LastSegment(string speaker) => speaker.Replace('\\', '/').Split('/')[^1];

    private static Bitmap? LoadBitmap(string? path)
    {
        if (path is null)
        {
            return null;
        }
        try
        {
            return new Bitmap(path);
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Log.Warning(e, "Could not load image {Path}", path);
            return null;
        }
    }
}

/// <summary>A prosody source choice; a null voice means DiffSinger models alone.</summary>
public sealed record ProsodyChoice(string Label, DiffTTS.Core.Prosody.TtsVoice? Voice)
{
    public override string ToString() => Label;
}

/// <summary>A main-language choice; a null code guesses the language from the text.</summary>
public sealed record LanguageChoice(string Label, string? Code)
{
    public override string ToString() => Label;
}
