using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;

namespace DiffTTS.App.Controls;

/// <summary>A labeled slider with a number field; a double click on it puts the default value back.</summary>
public sealed class ParamSlider : UserControl
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<ParamSlider, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<ParamSlider, double>(nameof(Minimum), 0);
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<ParamSlider, double>(nameof(Maximum), 1);
    public static readonly StyledProperty<double> DefaultValueProperty = AvaloniaProperty.Register<ParamSlider, double>(nameof(DefaultValue));
    public static readonly StyledProperty<int> DecimalsProperty = AvaloniaProperty.Register<ParamSlider, int>(nameof(Decimals), 2);
    public static readonly StyledProperty<bool> ShowSignProperty = AvaloniaProperty.Register<ParamSlider, bool>(nameof(ShowSign));
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<ParamSlider, string>(nameof(Label), "");

    private readonly Slider slider = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox field = new() { Width = 58, MinHeight = 24, Padding = new Thickness(4, 2), FontSize = 12, TextAlignment = Avalonia.Media.TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock caption = new() { VerticalAlignment = VerticalAlignment.Center };
    private bool updating;

    static ParamSlider()
    {
        ValueProperty.Changed.AddClassHandler<ParamSlider>((s, _) => s.Sync());
        MinimumProperty.Changed.AddClassHandler<ParamSlider>((s, _) => s.slider.Minimum = s.Minimum);
        MaximumProperty.Changed.AddClassHandler<ParamSlider>((s, _) => s.slider.Maximum = s.Maximum);
        DecimalsProperty.Changed.AddClassHandler<ParamSlider>((s, _) => s.Sync());
        ShowSignProperty.Changed.AddClassHandler<ParamSlider>((s, _) => s.Sync());
        LabelProperty.Changed.AddClassHandler<ParamSlider>((s, _) => s.caption.Text = s.Label);
    }

    public ParamSlider()
    {
        field.Classes.Add("compact");
        caption.Classes.Add("dim");
        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(field, Dock.Right);
        header.Children.Add(field);
        header.Children.Add(caption);
        var root = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4, 0, 4) };
        root.Children.Add(header);
        root.Children.Add(slider);
        Content = root;
        Background = Avalonia.Media.Brushes.Transparent;

        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !updating)
            {
                SetCurrentValue(ValueProperty, Math.Round(slider.Value, Math.Max(Decimals, 2)));
            }
        };
        field.LostFocus += (_, _) => Commit();
        field.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
            }
        };
        DoubleTapped += (_, e) =>
        {
            if (e.Source is not TextBox && !field.IsKeyboardFocusWithin)
            {
                SetCurrentValue(ValueProperty, DefaultValue);
                e.Handled = true;
            }
        };
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum
    {
        get => GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double DefaultValue
    {
        get => GetValue(DefaultValueProperty);
        set => SetValue(DefaultValueProperty, value);
    }

    public int Decimals
    {
        get => GetValue(DecimalsProperty);
        set => SetValue(DecimalsProperty, value);
    }

    /// <summary>Shows a plus sign for positive values.</summary>
    public bool ShowSign
    {
        get => GetValue(ShowSignProperty);
        set => SetValue(ShowSignProperty, value);
    }

    public string Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    private void Sync()
    {
        updating = true;
        slider.Minimum = Minimum;
        slider.Maximum = Maximum;
        slider.Value = Value;
        updating = false;
        var digits = Decimals > 0 ? "." + new string('0', Decimals) : "";
        field.Text = Value.ToString(ShowSign ? $"+0{digits};-0{digits};0{digits}" : $"0{digits}", CultureInfo.InvariantCulture);
    }

    private void Commit()
    {
        var text = (field.Text ?? "").Trim().Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            SetCurrentValue(ValueProperty, Math.Clamp(parsed, Minimum, Maximum));
        }
        Sync();
    }
}
