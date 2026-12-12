using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiffTTS.App.Services;
using DiffTTS.Core.Audio;
using DiffTTS.Core.Components;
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
    private readonly VoicevoxController voicevox;
    private readonly ComponentManager components = ComponentManager.Default();
    private readonly DispatcherTimer autosaveTimer;
    private string savedJson = string.Empty;
    private double playTotal;
    private double playSkip;
    private List<(LineViewModel Line, double Start, double End)> playMap = [];
    private readonly Dictionary<string, IReadOnlyList<string>> phonemeLists = [];

    public MainViewModel()
    {
        settings = AppSettings.Load();
        engine = new RenderEngine(settings);
        voicevox = new VoicevoxController(() => engine.Paths);
        ReloadVoices();
        Voices.CollectionChanged += (_, _) => RefreshFilteredVoices();
        RefreshFilteredVoices();
        Lines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(NoLines));
        Prosody = new ProsodyLibrary(engine);
        playbackTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => CheckPlayback());
        if (settings.LastScript is { } last && File.Exists(last))
        {
            TryOpen(last);
        }
        else if (File.Exists(AutosavePath))
        {
            TryOpen(AutosavePath, remember: false);
        }
        if (Lines.Count == 0 && Voices.Count > 0)
        {
            AddLine();
        }
        Status = Voices.Count == 0 ? Strings.Get("Status.NoVoices") : Strings.Get("Status.Ready");
        savedJson = BuildScript().ToJson();
        autosaveTimer = new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) => Autosave());
        autosaveTimer.Start();
        _ = CheckForUpdateAsync();
    }

    public ObservableCollection<VoiceItem> Voices { get; } = [];

    /// <summary>The voices whose name or singer matches the search box of the rail.</summary>
    public ObservableCollection<VoiceItem> FilteredVoices { get; } = [];

    [ObservableProperty]
    private string voiceFilter = "";

    partial void OnVoiceFilterChanged(string value) => RefreshFilteredVoices();

    private void RefreshFilteredVoices()
    {
        FilteredVoices.Clear();
        foreach (var voice in Voices.Where(v => VoiceFilter.Length == 0 || v.Name.Contains(VoiceFilter, StringComparison.CurrentCultureIgnoreCase) || v.SingerName.Contains(VoiceFilter, StringComparison.CurrentCultureIgnoreCase)))
        {
            FilteredVoices.Add(voice);
        }
    }
    public ObservableCollection<LineViewModel> Lines { get; } = [];
    public bool NoLines => Lines.Count == 0;
    public ProsodyLibrary Prosody { get; }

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

    /// <summary>The line being played and the position inside it, for the editor's playhead.</summary>
    [ObservableProperty]
    private LineViewModel? playingLine;

    [ObservableProperty]
    private double playheadSeconds;

    public string DeviceText => Strings.Format("Status.Device", Settings.Runner.ToString().ToUpperInvariant());

    [ObservableProperty]
    private string? scriptPath;

    public bool HasSelection => SelectedLine is not null;

    partial void OnSelectedLineChanged(LineViewModel? oldValue, LineViewModel? newValue)
    {
        CursorSeconds = 0;
        // The inspector rebinds its combo boxes now; what they write back while doing it is not a choice of the user.
        var moving = new[] { oldValue, newValue }.OfType<LineViewModel>().ToList();
        foreach (var line in moving)
        {
            line.WritesFrozen = true;
        }
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var line in moving)
            {
                line.WritesFrozen = false;
            }
        }, DispatcherPriority.Background);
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
        var line = new LineViewModel(voice, Prosody);
        if (after is not null)
        {
            line.CopySettingsFrom(after);
            line.Color = after.Color;
        }
        else
        {
            line.Prosody = Prosody.Default();
        }
        Hook(line);
        Lines.Insert(after is null ? Lines.Count : Lines.IndexOf(after) + 1, line);
        SelectedLine = line;
    }

    /// <summary>Puts <paramref name="texts"/> in new lines right after <paramref name="after"/>, each with its voice, color, speech source and settings. Returns the last new line.</summary>
    public LineViewModel? InsertLinesAfter(LineViewModel after, IEnumerable<string> texts)
    {
        var index = Lines.IndexOf(after);
        LineViewModel? last = null;
        foreach (var text in texts)
        {
            var line = new LineViewModel(after.Voice, Prosody) { Text = text };
            line.CopySettingsFrom(after);
            line.Color = after.Color;
            Hook(line);
            Lines.Insert(++index, line);
            last = line;
        }
        if (last is not null)
        {
            SelectedLine = last;
        }
        return last;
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
    private async Task NewTake(LineViewModel? line)
    {
        line ??= SelectedLine;
        if (line is not null)
        {
            line.Invalidate();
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
        Play(DttsScript.Mix([(line.Audio!.Samples, line.Audio.SampleRate, line.Settings with { PauseAfterMs = 0 })], line.Audio.SampleRate), line.Audio.SampleRate, [(line, 0, line.Audio.Seconds)], 0);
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
            var from = mix.Map.Count > 0 && mix.Map[0].Line == SelectedLine ? Math.Min(CursorSeconds, mix.Map[0].End - mix.Map[0].Start) : 0;
            var skip = Math.Clamp((int)(from * mix.SampleRate), 0, Math.Max(0, mix.Samples.Length - 1));
            Play(mix.Samples[skip..], mix.SampleRate, mix.Map, from);
        }
    }

    /// <summary>Space: pauses or resumes while something plays, otherwise starts playback.</summary>
    [RelayCommand]
    private async Task TogglePlayback()
    {
        if (player.IsPlaying)
        {
            player.TogglePause();
        }
        else
        {
            await Play();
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
        if (path.EndsWith(".ustx", StringComparison.OrdinalIgnoreCase))
        {
            await ExportUstx(path);
        }
        else if (await MixAll() is { } mix)
        {
            Wav.WriteMono16(path, mix.Samples, mix.SampleRate);
            Status = Strings.Format("Status.Exported", path);
        }
    }

    /// <summary>Renders every line and writes each one to its own WAV file in <paramref name="folder"/>.</summary>
    public async Task ExportSeparate(string folder)
    {
        Directory.CreateDirectory(folder);
        var index = 1;
        foreach (var line in Lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)))
        {
            if (!await Render(line))
            {
                return;
            }
            var audio = line.Audio!;
            var samples = DttsScript.Mix([(audio.Samples, audio.SampleRate, line.Settings with { PauseAfterMs = 0 })], audio.SampleRate);
            var name = string.Concat($"{index:000}_{line.Voice.Name}_{line.Text}".Take(60).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            Wav.WriteMono16(Path.Combine(folder, name + ".wav"), samples, audio.SampleRate);
            index++;
        }
        Status = Strings.Format("Status.Exported", folder);
    }

    /// <summary>Renders the timing of every line and writes the script as an OpenUtau project.</summary>
    private async Task ExportUstx(string path)
    {
        var lines = new List<UstxLine>();
        foreach (var line in Lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)))
        {
            if (!await Render(line))
            {
                return;
            }
            var take = line.Take!;
            var subbanks = line.Voice.Singer?.Subbanks ?? [];
            var language = line.Settings.Language ?? line.Voice.Preset.Language;
            var profile = DiffTTS.Core.G2p.LanguageProfiles.All.FirstOrDefault(p => p.LangCode == language) ?? DiffTTS.Core.G2p.LanguageProfiles.Generic;
            var color = subbanks.Any(b => b.Color == line.Color?.Label) ? line.Color?.Label : null;
            lines.Add(new UstxLine(SingerInfo.DirectoryOf(line.Voice.Preset), subbanks, color, profile.Name, line.Text,
                [.. take.Phrases.Select(p => p.Shifted((float)line.PitchShift - take.PitchShift))], line.PauseAfterMs,
                line.Voice.Preset.Prosody.ToPitchSettings() with { CenterMidi = line.Voice.Preset.Prosody.BaseMidi + (float)line.PitchShift, Range = (float)line.Range }, take.FrameMs, take.GapMs));
        }
        if (lines.Count > 0)
        {
            UstxExport.Save(path, lines);
            Status = Strings.Format("Status.Exported", path);
        }
    }

    private DttsScript BuildScript() => new()
    {
        Lines = [.. Lines.Select(l => l.SavedTake is { } take ? new ScriptLine(l.Voice.Name, l.Text, l.Settings, take.Phrases, take.PitchShift, l.LastRender) : new ScriptLine(l.Voice.Name, l.Text, l.Settings, RenderedWith: l.LastRender))],
    };

    public string WindowTitle => ScriptPath is { } path ? $"{Path.GetFileNameWithoutExtension(path)} - DiffTTS" : "DiffTTS";

    partial void OnScriptPathChanged(string? value) => OnPropertyChanged(nameof(WindowTitle));

    public void Save(string path)
    {
        var script = BuildScript();
        script.Save(path);
        savedJson = script.ToJson();
        ScriptPath = path;
        UpdateSettings(Settings with { LastScript = path });
        Status = Strings.Format("Status.Saved", path);
    }

    /// <summary>Starts an empty script.</summary>
    [RelayCommand]
    private void NewScript()
    {
        Lines.Clear();
        ScriptPath = null;
        UpdateSettings(Settings with { LastScript = null });
        AddLine();
        savedJson = BuildScript().ToJson();
    }

    private static string AutosavePath => Path.Combine(ToolPaths.Home, "autosave" + DttsScript.Extension);

    /// <summary>Writes the script when it changed since the last save: into its own file, or into the autosave file while it has no name.</summary>
    private void Autosave()
    {
        // While the window closes the list boxes can clear a line's voice; saving then would drop lines.
        if (Lines.Any(l => l.Voice is null))
        {
            return;
        }
        try
        {
            var script = BuildScript();
            var json = script.ToJson();
            if (json == savedJson || Lines.Count == 0)
            {
                return;
            }
            if (ScriptPath is { } path)
            {
                File.WriteAllText(path, json);
            }
            else
            {
                File.WriteAllText(AutosavePath, json);
            }
            savedJson = json;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Autosave failed");
        }
    }

    public void TryOpen(string path, bool remember = true)
    {
        try
        {
            var script = DttsScript.Load(path);
            var missing = new List<string>();
            Lines.Clear();
            foreach (var saved in script.Lines)
            {
                // By name, then by a name it had before, then by the acoustic model it was rendered with (the preset may have been renamed or recreated).
                var voice = Voices.FirstOrDefault(v => v.Name == saved.Voice) ?? Voices.FirstOrDefault(v => v.Preset.FormerNames.Contains(saved.Voice))
                    ?? (saved.RenderedWith?.AcousticModel is { } acoustic ? Voices.FirstOrDefault(v => string.Equals(v.Preset.Models.Acoustic, acoustic, StringComparison.OrdinalIgnoreCase)) : null);
                if (voice is null && Voices.Count > 0)
                {
                    voice = Voices[0];
                    missing.Add(saved.Voice);
                }
                if (voice is null)
                {
                    break;
                }
                var s = saved.Settings;
                var line = new LineViewModel(voice, Prosody) { Text = saved.Text };
                line.Color = voice.Colors.FirstOrDefault(c => c.Speaker is not null && s.Speaker is not null && c.Speaker.EndsWith(s.Speaker, StringComparison.OrdinalIgnoreCase)) ?? voice.DefaultColor;
                line.Language = line.LanguageChoices.FirstOrDefault(c => c.Code == s.Language) ?? line.LanguageChoices[0];
                line.Prosody = Prosody.Choice(s.Prosody);
                line.RunVoices = s.RunVoices is null ? null : new Dictionary<string, DiffTTS.Core.Prosody.TtsVoice>(s.RunVoices);
                line.RunVoicesText = saved.Text;
                line.LastRender = saved.RenderedWith;
                line.PitchShift = s.PitchShift;
                line.Range = s.Range;
                line.Speed = s.Speed;
                line.Volume = s.Volume;
                line.PauseAfterMs = s.PauseAfterMs;
                line.Steps = s.Steps ?? 0;
                if (saved.Phrases is { Count: > 0 } phrases)
                {
                    line.SetPending(phrases, saved.TakePitchShift);
                }
                Hook(line);
                Lines.Add(line);
            }
            SelectedLine = Lines.FirstOrDefault();
            ScriptPath = remember ? path : null;
            if (remember)
            {
                UpdateSettings(Settings with { LastScript = path });
            }
            savedJson = BuildScript().ToJson();
            Status = Strings.Format("Status.Opened", path);
            if (missing.Count > 0)
            {
                Status = Strings.Format("Status.VoiceMissing", Strings.Format("Status.VoicesNotFound", string.Join(", ", missing.Distinct()), Voices[0].Name));
            }
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Could not open {Path}", path);
            Status = Strings.Format("Status.Error", e.Message);
        }
    }

    /// <summary>Renames a voice and changes its icon and portrait. The voicebank is untouched; scripts saved before refer to the old name.</summary>
    public void EditVoice(VoiceItem item, string name, string? icon, string? portrait)
    {
        try
        {
            name = name.Trim();
            if (name.Length == 0)
            {
                return;
            }
            var edited = item.Preset with { IconPath = icon, PortraitPath = portrait };
            if (name != item.Name)
            {
                edited = edited with { FormerNames = [.. edited.FormerNames.Append(item.Name).Distinct()] };
                store.Rename(edited, name);
                edited = edited with { Name = name };
            }
            else
            {
                store.Save(edited);
            }
            var replacement = new VoiceItem(edited);
            var index = Voices.IndexOf(item);
            Voices[index] = replacement;
            foreach (var line in Lines.Where(l => l.Voice == item))
            {
                line.Voice = replacement;
            }
            Status = Strings.Format("Status.VoiceEdited", name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = Strings.Format("Status.Error", e.Message);
        }
    }

    [ObservableProperty]
    private string? updateUrl;

    [ObservableProperty]
    private string updateText = "";

    public bool HasUpdate => UpdateUrl is not null;

    partial void OnUpdateUrlChanged(string? value) => OnPropertyChanged(nameof(HasUpdate));

    /// <summary>Asks GitHub once, a few seconds after start, whether a newer release exists; a network error is only logged.</summary>
    private async Task CheckForUpdateAsync()
    {
        if (!Settings.CheckUpdates)
        {
            return;
        }
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            var current = (typeof(MainViewModel).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion ?? "0.0.0";
#if ONNXRUNTIME_CUDA
            var platform = OperatingSystem.IsWindows() ? "win-x64-cuda" : "linux-x64";
#else
            var platform = OperatingSystem.IsWindows() ? "win-x64" : "linux-x64";
#endif
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            if (await DiffTTS.Core.Updates.UpdateChecker.CheckAsync(http, current, platform, Settings.UpdatePrereleases) is { } update)
            {
                pendingUpdate = update;
                UpdateText = Strings.Format("Update.Available", update.Version);
                UpdateUrl = update.PageUrl;
                Log.Information("Update {Version} is available: {Url}", update.Version, update.PageUrl);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Information("Update check failed: {Message}", e.Message);
        }
    }

    private DiffTTS.Core.Updates.UpdateInfo? pendingUpdate;

    [ObservableProperty]
    private bool updating;

    /// <summary>Downloads the update (checked against the sha256 of its appcast), then quits so a script can copy the new files over the app folder and start it again. Without a checksum or a writable folder the release page opens instead.</summary>
    [RelayCommand]
    private async Task InstallUpdate()
    {
        if (pendingUpdate is not { } update || Updating)
        {
            return;
        }
        var appDir = AppContext.BaseDirectory;
        if (!update.CanInstall || !DiffTTS.Core.Updates.UpdateInstaller.CanWrite(appDir) || Environment.ProcessPath is not { } exe)
        {
            OpenUpdate();
            return;
        }
        Updating = true;
        try
        {
            var staged = await DiffTTS.Core.Updates.UpdateInstaller.PrepareAsync(update, p => Dispatcher.UIThread.Post(() => UpdateText = Strings.Format("Update.Downloading", (int)(p * 100))), CancellationToken.None);
            Autosave();
            DiffTTS.Core.Updates.UpdateInstaller.Launch(staged, appDir.TrimEnd(Path.DirectorySeparatorChar), exe);
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or NotSupportedException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Update failed");
            Status = Strings.Format("Status.Error", e.Message);
            UpdateText = Strings.Format("Update.Available", update.Version);
        }
        finally
        {
            Updating = false;
        }
    }

    /// <summary>Opens the release page in the browser.</summary>
    [RelayCommand]
    private void OpenUpdate()
    {
        if (UpdateUrl is { } url && url.StartsWith("https://", StringComparison.Ordinal))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    /// <summary>Takes a voice out of the list: its preset file is deleted (the singer's folder is not touched). Lines that used it move to the first remaining voice; with none left they are removed.</summary>
    public void RemoveVoice(VoiceItem item)
    {
        try
        {
            store.Delete(item.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = Strings.Format("Status.Error", e.Message);
            return;
        }
        Voices.Remove(item);
        var other = Voices.FirstOrDefault();
        foreach (var line in Lines.Where(l => l.Voice == item).ToList())
        {
            if (other is null)
            {
                Lines.Remove(line);
            }
            else
            {
                line.Voice = other;
            }
        }
        Status = Strings.Format("Status.VoiceRemoved", item.Name);
    }

    public bool HasVoiceAt(string singerDir) => Voices.Any(v => string.Equals(Path.GetFullPath(SingerInfo.DirectoryOf(v.Preset)).TrimEnd('/', '\\'), Path.GetFullPath(singerDir).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase));

    /// <summary>Makes a voice preset for an OpenUtau DiffSinger singer folder and adds it to the voice list.</summary>
    public void AddVoice(string singerDir, bool select = true)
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
            var errors = VoiceValidator.Validate(preset, engine.Paths.OpenUtauDependencies, engine.Paths.FallbackVocoder).Where(i => i.Severity == IssueSeverity.Error).ToList();
            if (errors.Count > 0)
            {
                Status = Strings.Format("Status.Error", string.Join("; ", errors));
                return;
            }
            store.Save(preset);
            var item = new VoiceItem(preset);
            Voices.Add(item);
            if (select && SelectedLine is { } line)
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

    /// <summary>The settings dialog's model. Installing components reloads the tool paths; starting VOICEVOX makes its voices listable.</summary>
    public SettingsViewModel CreateSettingsModel() => new(Settings, voicevox, components, () => _ = Task.Run(engine.ReloadTools).ContinueWith(_ => Dispatcher.UIThread.Post(Prosody.Refresh)), () => Dispatcher.UIThread.Post(() =>
    {
        Prosody.ForgetVoicevox();
        _ = Prosody.LoadVoicevoxAsync();
    }));

    public void UpdateSettings(AppSettings value)
    {
        Settings = value;
        value.Save();
        engine.Apply(value);
    }

    private VoicePreset PresetFor(LineViewModel line) =>
        line.Voice.Preset with { Render = line.Voice.Preset.Render with { Steps = Settings.Steps, Depth = Settings.Depth } };

    /// <summary>Phonemes the voice can sing and the G2P accepts, for the phoneme editor's suggestions.</summary>
    public async Task<IReadOnlyList<string>> PhonemesAsync(LineViewModel line)
    {
        if (!phonemeLists.TryGetValue(line.Voice.Name, out var list))
        {
            list = await engine.WithVoiceAsync(PresetFor(line), line.Settings, line.Text, tts =>
            {
                var g2p = tts.G2p.For(tts.G2p.Primary);
                var all = tts.Voice.Synthesizer.Acoustic.Files.Phonemes.Keys.Order(StringComparer.Ordinal).ToList();
                var valid = all.Where(g2p.IsValidSymbol).ToList();
                return (IReadOnlyList<string>)(valid.Count > 0 ? valid : all);
            });
            phonemeLists[line.Voice.Name] = list;
        }
        return list;
    }

    /// <summary>Runs a phoneme edit that needs the voice's G2P; a rejected edit leaves a message in the status bar and returns null.</summary>
    public async Task<TimedPhrase?> EditAsync(LineViewModel line, Func<DiffTTS.Core.G2p.G2pSet, TimedPhrase> edit)
    {
        try
        {
            return await engine.WithVoiceAsync(PresetFor(line), line.Settings, line.Text, tts => edit(tts.G2p));
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException)
        {
            Status = Strings.Format("Status.Error", e.Message);
            return null;
        }
    }

    private readonly Dictionary<LineViewModel, CancellationTokenSource> pendingRenders = [];

    private void Hook(LineViewModel line) => line.EditsChanged += OnLineEdited;

    /// <summary>Renders a line again once its edits stop coming (a boundary being dragged sends many).</summary>
    private async void OnLineEdited(object? sender, EventArgs e)
    {
        if (sender is not LineViewModel line)
        {
            return;
        }
        if (pendingRenders.Remove(line, out var previous))
        {
            await previous.CancelAsync();
        }
        var cts = pendingRenders[line] = new CancellationTokenSource();
        try
        {
            await Task.Delay(400, cts.Token);
            pendingRenders.Remove(line);
            await Render(line);
        }
        catch (OperationCanceledException)
        {
            // A newer edit took over.
        }
    }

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

    /// <summary>Makes the audio of a line current. The TTS is asked only when the line has no take that fits its text, voice, source, language and speed.</summary>
    private async Task<bool> Render(LineViewModel line)
    {
        while (true)
        {
            if (line.RenderTask is { IsCompleted: false } running)
            {
                if (!await running)
                {
                    return false;
                }
                continue;
            }
            if (line.IsRendered(Settings.Steps, Settings.Depth))
            {
                return true;
            }
            var task = RenderOnce(line);
            line.RenderTask = task;
            if (!await task)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Times one sentence of a rendered line again with the voices now picked for its runs. Only the changed run takes its timing and pitch from it; the rest of the sentence and
    /// the other sentences keep their timing and every edit made to them. If the new take does not line up with the old sentence, the new one replaces it whole.
    /// </summary>
    public async Task RetakeSentenceAsync(LineViewModel line, int sentence, int run)
    {
        if (line.Take is not { } take || sentence < 0 || sentence >= take.Phrases.Count)
        {
            return;
        }
        line.IsBusy = true;
        line.Status = Strings.Get("Status.Rendering");
        try
        {
            var fresh = await engine.RetakeSentenceAsync(PresetFor(line), line.Settings, line.Text, sentence);
            var phrases = take.Phrases.ToList();
            // The take's other sentences were made for take.PitchShift; this one was made for the line's current shift.
            fresh = fresh.Shifted(take.PitchShift - (float)line.PitchShift);
            // Only the run that was changed takes its timing and pitch from the new take; the rest of the sentence keeps what it had, edits included.
            phrases[sentence] = PhraseEdits.MergeRetake(phrases[sentence], fresh, run) ?? fresh;
            line.Edit(phrases);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error(e, "Could not time the sentence again");
            line.Status = Strings.Format("Status.Error", e.Message);
        }
        finally
        {
            line.IsBusy = false;
        }
    }

    private async Task<bool> RenderOnce(LineViewModel line)
    {
        var steps = Settings.Steps;
        var depth = Settings.Depth;
        if (string.IsNullOrWhiteSpace(line.Text))
        {
            line.Status = Strings.Get("Status.Empty");
            return false;
        }
        if (line.RunVoices is not null && line.RunVoicesText != line.Text)
        {
            line.RunVoices = null;
        }
        var preset = PresetFor(line);
        var settings = line.Settings;
        var text = line.Text;
        line.IsBusy = true;
        line.Status = Strings.Get("Status.Rendering");
        Status = Strings.Format("Status.RenderingLine", Lines.IndexOf(line) + 1, line.Voice.Name);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            if (!line.HasCurrentTake)
            {
                var saved = line.PendingTake;
                line.SetTake(saved is { } pending
                    ? await engine.RestoreAsync(preset, settings, text, pending.Phrases, pending.PitchShift)
                    : await engine.TakeAsync(preset, settings, text));
            }
            var key = line.RenderKey(steps, depth);
            // Sentences that are already rendered stay "done" while the others wait their turn.
            var states = line.PhraseStates;
            if (states is null || states.Count != line.Take!.Phrases.Count)
            {
                line.PhraseStates = [.. line.Take!.Phrases.Select(_ => PhraseState.Pending)];
            }
            var audio = await engine.RenderAsync(preset, settings, text, line.Take!, (index, state) => Dispatcher.UIThread.Post(() => line.SetPhraseState(index, state)));
            line.SetAudio(audio, key, (steps, depth));
            line.PhraseStates = [.. line.Take!.Phrases.Select(_ => PhraseState.Done)];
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

    private async Task<MixedLines?> MixAll(int first = 0)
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
        var map = new List<(LineViewModel Line, double Start, double End)>();
        var at = 0.0;
        foreach (var line in lines)
        {
            map.Add((line, at, at + line.Audio!.Seconds));
            at += line.Audio.Seconds + line.PauseAfterMs / 1000;
        }
        return new MixedLines(DttsScript.Mix(lines.Select(l => (l.Audio!.Samples, l.Audio.SampleRate, l.Settings)), rate), rate, map);
    }

    private sealed record MixedLines(float[] Samples, int SampleRate, List<(LineViewModel Line, double Start, double End)> Map);

    private void Play(float[] samples, int sampleRate, List<(LineViewModel Line, double Start, double End)> map, double skipSeconds)
    {
        player.Play(samples, sampleRate);
        playMap = map;
        playSkip = skipSeconds;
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
            PlayingLine = null;
            return;
        }
        var t = player.Position + playSkip;
        var current = playMap.FirstOrDefault(m => t >= m.Start && t < m.End);
        PlayingLine = current.Line;
        PlayheadSeconds = current.Line is null ? 0 : t - current.Start;
    }

    private static string FormatTime(double seconds, double total) =>
        FormattableString.Invariant($"{(int)seconds / 60:00}:{seconds % 60:00.0} / {(int)total / 60:00}:{total % 60:00.0}");

    public void Dispose()
    {
        Autosave();
        autosaveTimer.Stop();
        playbackTimer.Stop();
        player.Dispose();
        engine.Dispose();
        voicevox.Dispose();
        components.Dispose();
    }
}
