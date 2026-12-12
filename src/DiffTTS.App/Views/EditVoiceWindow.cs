using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using DiffTTS.App.Services;
using DiffTTS.App.ViewModels;

namespace DiffTTS.App.Views;

/// <summary>Edits what the app shows for a voice: its name, icon and portrait. Closes with true on OK.</summary>
public sealed class EditVoiceWindow : Window
{
    private readonly TextBox name = new();
    private readonly TextBox icon = new() { PlaceholderText = Strings.Get("Voice.FromCharacter") };
    private readonly TextBox portrait = new() { PlaceholderText = Strings.Get("Voice.FromCharacter") };

    public EditVoiceWindow(VoiceItem voice)
    {
        Title = Strings.Get("Voice.EditTitle");
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://DiffTTS/Assets/icon.png")));
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        name.Text = voice.Name;
        icon.Text = voice.Preset.IconPath;
        portrait.Text = voice.Preset.PortraitPath;
        var ok = new Button { Content = Strings.Get("Settings.Ok"), Classes = { "accent" }, MinWidth = 90 };
        ok.Click += (_, _) => Close(true);
        var cancel = new Button { Content = Strings.Get("Settings.Cancel"), Classes = { "flat" }, MinWidth = 90 };
        cancel.Click += (_, _) => Close(false);
        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Strings.Get("Voice.Name") },
                name,
                new TextBlock { Text = Strings.Get("Voice.Icon") },
                Row(icon),
                new TextBlock { Text = Strings.Get("Voice.Portrait") },
                Row(portrait),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { cancel, ok } },
            },
        };
    }

    public string VoiceName => name.Text ?? "";

    public string? IconPath => string.IsNullOrWhiteSpace(icon.Text) ? null : icon.Text.Trim();

    public string? PortraitPath => string.IsNullOrWhiteSpace(portrait.Text) ? null : portrait.Text.Trim();

    private DockPanel Row(TextBox box)
    {
        var browse = new Button { Content = "\u2026", Classes = { "flat" }, Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                FileTypeFilter = [new FilePickerFileType(Strings.Get("Dialog.Image")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            {
                box.Text = path;
            }
        };
        var clear = new Button { Content = "\u00d7", Classes = { "flat" } };
        clear.Click += (_, _) => box.Text = "";
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(browse, Dock.Right);
        var row = new DockPanel();
        row.Children.Add(clear);
        row.Children.Add(browse);
        row.Children.Add(box);
        return row;
    }
}
