using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using DiffTTS.App.Services;

namespace DiffTTS.App.Views;

/// <summary>Lists the singers found under a folder with a check box each; closes with the chosen folders, or null on cancel.</summary>
public sealed class PickSingersWindow : Window
{
    private readonly List<(CheckBox Box, string Dir)> items = [];

    public PickSingersWindow(string root, IReadOnlyList<string> singers)
    {
        Title = Strings.Get("Dialog.PickSingersTitle");
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://DiffTTS/Assets/icon.png")));
        Width = 560;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var list = new StackPanel { Spacing = 2 };
        foreach (var dir in singers)
        {
            var box = new CheckBox { IsChecked = true, Content = Path.GetRelativePath(root, dir) };
            items.Add((box, dir));
            list.Children.Add(box);
        }
        var all = new Button { Content = Strings.Get("Dialog.SelectAll"), Classes = { "flat" } };
        all.Click += (_, _) => Toggle(true);
        var none = new Button { Content = Strings.Get("Dialog.SelectNone"), Classes = { "flat" } };
        none.Click += (_, _) => Toggle(false);
        var ok = new Button { Content = Strings.Get("Settings.Ok"), Classes = { "accent" }, MinWidth = 90 };
        ok.Click += (_, _) => Close(items.Where(i => i.Box.IsChecked == true).Select(i => i.Dir).ToList());
        var cancel = new Button { Content = Strings.Get("Settings.Cancel"), Classes = { "flat" }, MinWidth = 90 };
        cancel.Click += (_, _) => Close(null);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { all, none } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } };
        var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        buttons.Children.Add(left);
        var layout = new DockPanel { Margin = new Thickness(16) };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(new TextBlock { Text = Strings.Format("Dialog.PickSingersHeader", singers.Count) });
        var search = new TextBox { PlaceholderText = Strings.Get("Rail.Search") };
        search.TextChanged += (_, _) =>
        {
            foreach (var (box, _) in items)
            {
                box.IsVisible = string.IsNullOrWhiteSpace(search.Text) || ((string?)box.Content ?? "").Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
            }
        };
        header.Children.Add(search);
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(header);
        layout.Children.Add(buttons);
        layout.Children.Add(new ScrollViewer { Content = list });
        Content = layout;
    }

    private void Toggle(bool value)
    {
        foreach (var (box, _) in items.Where(i => i.Box.IsVisible))
        {
            box.IsChecked = value;
        }
    }
}
