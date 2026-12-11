using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiffTTS.App.Services;
using DiffTTS.Core.Audio;
using DiffTTS.Core.Editing;
using DiffTTS.Core.Onnx;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;
using Serilog;

namespace DiffTTS.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly PresetStore store = PresetStore.Default();
    private readonly AudioPlayer player = new();
    private readonly DispatcherTimer playbackTimer;
    private readonly RenderEngine engine;
    private double playTotal;

    public MainViewModel()
    {
        settings = AppSettings.Load();
        engine = new RenderEngine(settings);
        ReloadVoices();
        Lines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(NoLines));
        ProsodyChoices = [new ProsodyChoice(Strings.Get("Prosody.DsOnly"), null), .. engine.Catalog.Select(e => new ProsodyChoice(e.Label, e.Voice))];
        playbackTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => CheckPlayback());
        if (settings.LastScript is { } last && File.Exists(last))
        {
            TryOpen(last);
        }
        if (Lines.Count == 0 && Voices.Count > 0)
        {
            AddLine();
        }
        Status = Voices.Count == 0 ? Strings.Get("Status.NoVoices") : Strings.Get("Status.Ready");
    }

    public ObservableCollection<VoiceItem> Voices { get; } = [];
    public ObservableCollection<LineViewModel> Lines { get; } = [];
    public bool NoLines => Lines.Count == 0;
    public ObservableCollection<ProsodyChoice> ProsodyChoices { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeviceText))]
    private AppSettings settings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private LineViewModel? selectedLine;

    [ObservableProperty]
    private string status = "";

    [ObservableProperty]
    private bool isPlaying;

    [ObservableProperty]
    private string timeText = FormatTime(0, 0);

    /// <summary>Playback start inside the selected line, set by the phrase editor.</summary>
    public double CursorSeconds { get; set; }

    public string DeviceText => Strings.Format("Status.Device", Settings.Runner.ToString().ToUpperInvariant());

    [ObservableProperty]
    private string? scriptPath;

    public bool HasSelection => SelectedLine is not null;

    partial void OnSelectedLineChanged(LineViewModel? oldValue, LineViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }
        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }
    }

    [RelayCommand]
    private void AddLine()
    {
        var after = SelectedLine ?? Lines.LastOrDefault();
        var voice = after?.Voice ?? Voices.FirstOrDefault();
        if (voice is null)
        {
            Status = Strings.Get("Status.NoVoices");
            return;
        }
        var line = new LineViewModel(voice);
        if (after is not null)
        {
            line.CopySettingsFrom(after);
            line.Color = after.Color;
        }
        else
        {
            line.Prosody = DefaultProsody();
        }
        Lines.Insert(after is null ? Lines.Count : Lines.IndexOf(after) + 1, line);
        SelectedLine = line;
    }

    [RelayCommand]
    private void RemoveLine(LineViewModel? line)
    {
        line ??= SelectedLine;
        if (line is null)
        {
            return;
        }
        var index = Lines.IndexOf(line);
        Lines.Remove(line);
        SelectedLine = Lines.Count == 0 ? null : Lines[Math.Min(index, Lines.Count - 1)];
    }

    [RelayCommand]
    private void MoveUp() => MoveLine(-1);

    [RelayCommand]
    private void MoveDown() => MoveLine(1);

    [RelayCommand]
    private void SwapInspector() => UpdateSettings(Settings with { InspectorSide = Settings.InspectorSide == PanelSide.Left ? PanelSide.Right : PanelSide.Left });

    [RelayCommand]
    private void SwapRail() => UpdateSettings(Settings with { RailSide = Settings.RailSide == PanelSide.Left ? PanelSide.Right : PanelSide.Left });

    [RelayCommand]
    private void TogglePortrait() => UpdateSettings(Settings with { ShowPortrait = !Settings.ShowPortrait });

    [RelayCommand]
    private void ToggleTheme() => UpdateSettings(Settings with { Theme = Settings.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark });

    /// <summary>Gives the selected line the voice of a rail card.</summary>
    [RelayCommand]
    private void PickVoice(VoiceItem? voice)
    {
        if (voice is not null && SelectedLine is { } line)
        {
            line.Voice = voice;
        }
    }

    private void MoveLine(int delta)
    {
        if (SelectedLine is not { } line)
        {
            return;
        }
        var index = Lines.IndexOf(line);
        var target = Math.Clamp(index + delta, 0, Lines.Count - 1);
        if (target != index)
        {
            Lines.Move(index, target);
        }
    }

    [RelayCommand]
    private void ApplyToAll()
    {
        if (SelectedLine is not { } source)
        {
            return;
        }
        foreach (var line in Lines.Where(l => l != source))
        {
            line.CopySettingsFrom(source);
        }
    }

    [RelayCommand]
    private async Task RenderLine(LineViewModel? line)
    {
        line ??= SelectedLine;
        if (line is not null)
        {
            await Render(line);
        }
    }

    [RelayCommand]
    private async Task PlayLine(LineViewModel? line)
    {
        line ??= SelectedLine;
        if (line is null || !await Render(line))
        {
            return;
        }
        SelectedLine = line;
        Play(DttsScript.Mix([(line.Audio!.Samples, line.Audio.SampleRate, line.Settings with { PauseAfterMs = 0 })], line.Audio.SampleRate), line.Audio.SampleRate);
    }

    [RelayCommand]
    private async Task RenderAll()
    {
        foreach (var line in Lines.ToList())
        {
            if (!await Render(line))
            {
                return;
            }
        }
    }

    /// <summary>Plays from the cursor in the selected line to the end of the script.</summary>
    [RelayCommand]
    private async Task Play()
    {
        var first = SelectedLine is { } line ? Lines.IndexOf(line) : 0;
        if (await MixAll(first) is { } mix)
        {
            var skip = Math.Clamp((int)(CursorSeconds * mix.SampleRate), 0, Math.Max(0, mix.Samples.Length - 1));
            Play(mix.Samples[skip..], mix.SampleRate);
        }
    }

    [RelayCommand]
    private void Stop()
    {
        player.Stop();
        CheckPlayback();
    }

    /// <summary>Renders every line and writes them, one after another, to a WAV file.</summary>
    public async Task Export(string path)
    {
        if (await MixAll() is { } mix)
        {
            Wav.WriteMono16(path, mix.Samples, mix.SampleRate);
            Status = Strings.Format("Status.Exported", path);
        }
    }

    public void Save(string path)
    {
        var script = new DttsScript { Lines = [.. Lines.Select(l => new ScriptLine(l.Voice.Name, l.Text, l.Settings))] };
        script.Save(path);
        ScriptPath = path;
        UpdateSettings(Settings with { LastScript = path });
        Status = Strings.Format("Status.Saved", path);
    }

    public void TryOpen(string path)
    {
        try
        {
            var script = DttsScript.Load(path);
            Lines.Clear();
            foreach (var saved in script.Lines)
            {
                var voice = Voices.FirstOrDefault(v => v.Name == saved.Voice) ?? Voices.FirstOrDefault();
                if (voice is null)
                {
                    break;
                }
                var s = saved.Settings;
                var line = new LineViewModel(voice) { Text = saved.Text };
                line.Color = voice.Colors.FirstOrDefault(c => c.Speaker is not null && s.Speaker is not null && c.Speaker.EndsWith(s.Speaker, StringComparison.OrdinalIgnoreCase)) ?? voice.DefaultColor;
                line.Language = line.LanguageChoices.FirstOrDefault(c => c.Code == s.Language) ?? line.LanguageChoices[0];
                line.Prosody = ProsodyChoices.FirstOrDefault(c => c.Voice == s.Prosody) ?? (s.Prosody is null ? ProsodyChoices[0] : DefaultProsody());
                line.PitchShift = s.PitchShift;
                line.Range = s.Range;
                line.Speed = s.Speed;
                line.Volume = s.Volume;
                line.PauseAfterMs = s.PauseAfterMs;
                line.Steps = s.Steps ?? 0;
                Lines.Add(line);
            }
            SelectedLine = Lines.FirstOrDefault();
            ScriptPath = path;
            UpdateSettings(Settings with { LastScript = path });
            Status = Strings.Format("Status.Opened", path);
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Could not open {Path}", path);
            Status = Strings.Format("Status.Error", e.Message);
        }
    }

    /// <summary>Makes a voice preset for an OpenUtau DiffSinger singer folder and adds it to the voice list.</summary>
    public void AddVoice(string singerDir)
    {
        try
        {
            var info = OpenUtauSinger.Info(singerDir);
            var speaker = (info.Subbanks.Count > 0 ? info.Subbanks[0].Suffix : null)?.Replace('\\', '/').Split('/')[^1];
            var name = info.Name;
            for (var i = 2; store.Names().Contains(name, StringComparer.OrdinalIgnoreCase); i++)
            {
                name = $"{info.Name} {i}";
            }
            var preset = OpenUtauSinger.CreatePreset(singerDir, name, speaker, "ru");
            var languages = DiffTTS.Core.DiffSinger.DsModelFiles.Load(preset.Models.Acoustic).Languages.Keys.ToList();
            preset = preset with { Language = languages.Count == 0 || languages.Contains("ru") ? "ru" : languages[0] };
            var errors = VoiceValidator.Validate(preset, engine.Paths.OpenUtauDependencies).Where(i => i.Severity == IssueSeverity.Error).ToList();
            if (errors.Count > 0)
            {
                Status = Strings.Format("Status.Error", string.Join("; ", errors));
                return;
            }
            store.Save(preset);
            var item = new VoiceItem(preset);
            Voices.Add(item);
            if (SelectedLine is { } line)
            {
                line.Voice = item;
            }
            Status = Strings.Format("Status.VoiceAdded", preset.Name);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
        {
            Log.Warning(e, "Could not add a voice from {Dir}", singerDir);
            Status = Strings.Format("Status.Error", e.Message);
        }
    }

    public void UpdateSettings(AppSettings value)
    {
        Settings = value;
        value.Save();
        engine.Apply(value);
    }

    private ProsodyChoice DefaultProsody() =>
        ProsodyChoices.FirstOrDefault(c => c.Voice?.Engine == ProsodyServices.QwenEngine && c.Voice.Voice == "vivian")
        ?? ProsodyChoices.FirstOrDefault(c => c.Voice?.Engine == ProsodyServices.QwenEngine)
        ?? ProsodyChoices[0];

    private void ReloadVoices()
    {
        Voices.Clear();
        foreach (var name in store.Names())
        {
            try
            {
                Voices.Add(new VoiceItem(store.Load(name)));
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
            {
                Log.Warning(e, "Skipping voice {Name}", name);
            }
        }
    }

    private async Task<bool> Render(LineViewModel line)
    {
        var steps = Settings.Steps;
        var depth = Settings.Depth;
        if (line.IsRendered(steps, depth))
        {
            return true;
        }
        if (string.IsNullOrWhiteSpace(line.Text))
        {
            line.Status = Strings.Get("Status.Empty");
            return false;
        }
        var key = line.RenderKey(steps, depth);
        var preset = line.Voice.Preset with { Render = line.Voice.Preset.Render with { Steps = steps, Depth = depth } };
        line.IsBusy = true;
        line.Status = Strings.Get("Status.Rendering");
        Status = Strings.Format("Status.RenderingLine", Lines.IndexOf(line) + 1, line.Voice.Name);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var audio = await engine.RenderAsync(preset, line.Settings, line.Text);
            line.SetAudio(audio, key, (steps, depth));
            Status = Strings.Format("Status.RenderedLine", Lines.IndexOf(line) + 1, watch.Elapsed.TotalSeconds);
            return true;
        }
        catch (Exception e)
        {
            Log.Error(e, "Render failed");
            line.Status = Strings.Format("Status.Error", e.Message);
            Status = line.Status;
            return false;
        }
        finally
        {
            line.IsBusy = false;
        }
    }

    private async Task<LineAudio?> MixAll(int first = 0)
    {
        var lines = Lines.Skip(first).Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
        foreach (var line in lines)
        {
            if (!await Render(line))
            {
                return null;
            }
        }
        if (lines.Count == 0)
        {
            return null;
        }
        var rate = lines[0].Audio!.SampleRate;
        return new LineAudio(DttsScript.Mix(lines.Select(l => (l.Audio!.Samples, l.Audio.SampleRate, l.Settings)), rate), rate);
    }

    private void Play(float[] samples, int sampleRate)
    {
        player.Play(samples, sampleRate);
        playTotal = samples.Length / (double)sampleRate;
        IsPlaying = player.IsPlaying;
        CheckPlayback();
        playbackTimer.Start();
    }

    private void CheckPlayback()
    {
        IsPlaying = player.IsPlaying;
        TimeText = FormatTime(IsPlaying ? player.Position : 0, playTotal);
        if (!IsPlaying)
        {
            playbackTimer.Stop();
        }
    }

    private static string FormatTime(double seconds, double total) =>
        FormattableString.Invariant($"{(int)seconds / 60:00}:{seconds % 60:00.0} / {(int)total / 60:00}:{total % 60:00.0}");

    public void Dispose()
    {
        playbackTimer.Stop();
        player.Dispose();
        engine.Dispose();
    }
}
