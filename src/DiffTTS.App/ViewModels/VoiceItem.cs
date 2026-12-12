using DiffTTS.App.Services;
using Avalonia.Media;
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
        Icon = LoadBitmap(preset.IconPath ?? Singer?.Image);
        Portrait = LoadBitmap(preset.PortraitPath ?? Singer?.Portrait);
        var own = preset.Speakers.Acoustic;
        Colors = [.. (Singer?.Subbanks ?? []).Where(s => s.Suffix.Length > 0).Select(s => new ColorItem(s.Color, s.Suffix))];
        if (Colors.Count == 0)
        {
            Colors = [new ColorItem(own is null ? "-" : LastSegment(own), null)];
        }
        try
        {
            var acoustic = DiffTTS.Core.DiffSinger.DsModelFiles.Load(preset.Models.Acoustic);
            var languages = acoustic.Languages.Keys.Order(StringComparer.Ordinal).ToList();
            Languages = languages.Count > 0 ? languages : [preset.Language];
            Curves = DiffTTS.Core.Synthesis.PhraseCurves.For(acoustic.Config, preset.Models.Variance is not null);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
        {
            Log.Warning(e, "Could not read the models of {Voice}", preset.Name);
            Languages = [preset.Language];
            Curves = [DiffTTS.Core.Synthesis.PhraseCurves.PitchDeviation];
        }
        var hue = HueOf(preset.Name);
        Chip = new SolidColorBrush(new HslColor(1, hue, 0.55, 0.56).ToRgb());
        Soft = new SolidColorBrush(new HslColor(0.3, hue, 0.55, 0.56).ToRgb());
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

    /// <summary>Stable color of the voice for chips and row stripes, and a see-through version for backgrounds.</summary>
    public IBrush Chip { get; }
    public IBrush Soft { get; }

    /// <summary>Curves the voice's models take (pitch deviation, gender, velocity and the variance channels the acoustic model reads).</summary>
    public IReadOnlyList<DiffTTS.Core.Synthesis.CurveInfo> Curves { get; }

    /// <summary>Languages of the acoustic model.</summary>
    public IReadOnlyList<string> Languages { get; }
    public ColorItem DefaultColor { get; }

    public override string ToString() => Name;

    /// <summary>Hue in degrees from the name (FNV-1a), the same on every run.</summary>
    private static double HueOf(string name)
    {
        var hash = 2166136261u;
        foreach (var c in name)
        {
            hash = (hash ^ c) * 16777619u;
        }
        return hash % 360;
    }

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
    /// <summary>Resource key of the label when it is translated (DiffSinger alone); voices are named by their models.</summary>
    public string? Key => Voice is null ? "Prosody.DsOnly" : null;

    public override string ToString() => Key is { } key ? Strings.Get(key) : Label;
}

/// <summary>A main-language choice; a null code guesses the language from the text.</summary>
public sealed record LanguageChoice(string? Code)
{
    public string Key => Code is null ? "Lang.auto" : "Lang." + Code;

    public string Label => Strings.TryGet(Key, out var name) ? name : Code ?? "";

    public override string ToString() => Label;
}
