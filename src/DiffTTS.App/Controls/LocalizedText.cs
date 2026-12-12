using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DiffTTS.App.Services;

namespace DiffTTS.App.Controls;

/// <summary>A TextBlock whose text is a resource key; it looks the key up again when the language changes. Without a known key it shows <see cref="Fallback"/>.</summary>
public sealed class LocalizedText : TextBlock
{
    public static readonly StyledProperty<string?> KeyProperty = AvaloniaProperty.Register<LocalizedText, string?>(nameof(Key));
    public static readonly StyledProperty<string?> FallbackProperty = AvaloniaProperty.Register<LocalizedText, string?>(nameof(Fallback));

    static LocalizedText()
    {
        KeyProperty.Changed.AddClassHandler<LocalizedText>((s, _) => s.Refresh());
        FallbackProperty.Changed.AddClassHandler<LocalizedText>((s, _) => s.Refresh());
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public string? Key
    {
        get => GetValue(KeyProperty);
        set => SetValue(KeyProperty, value);
    }

    public string? Fallback
    {
        get => GetValue(FallbackProperty);
        set => SetValue(FallbackProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Strings.Changed += Refresh;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Strings.Changed -= Refresh;
        base.OnDetachedFromVisualTree(e);
    }

    private void Refresh() => Text = Key is not null && Strings.TryGet(Key, out var text) ? text : Fallback ?? Key;
}
