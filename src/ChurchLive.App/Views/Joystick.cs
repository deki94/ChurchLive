using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace ChurchLive.App.Views;

/// <summary>
/// Pan/tilt pad: drag from the centre to move; the further, the faster. Releasing (or losing the pointer)
/// always returns to 0/0, which stops the camera. X: -1 left .. 1 right, Y: -1 down .. 1 up.
/// </summary>
public sealed class Joystick : Control
{
    public static readonly StyledProperty<double> XValueProperty =
        AvaloniaProperty.Register<Joystick, double>(nameof(XValue), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> YValueProperty =
        AvaloniaProperty.Register<Joystick, double>(nameof(YValue), defaultBindingMode: BindingMode.TwoWay);

    private static readonly IBrush Background = new SolidColorBrush(Color.Parse("#16191E"));
    private static readonly IPen Border = new Pen(new SolidColorBrush(Color.Parse("#2E333B")), 1);
    private static readonly IPen Cross = new Pen(new SolidColorBrush(Color.Parse("#2A2F37")), 1);
    private static readonly IBrush Knob = new SolidColorBrush(Color.Parse("#3B4250"));
    private static readonly IBrush KnobActive = new SolidColorBrush(Color.Parse("#3B82F6"));
    private static readonly IPen KnobRim = new Pen(new SolidColorBrush(Color.Parse("#5B6575")), 1.5);
    private static readonly IBrush Label = new SolidColorBrush(Color.Parse("#6B7280"));

    private bool _dragging;

    static Joystick()
    {
        AffectsRender<Joystick>(XValueProperty, YValueProperty);
        FocusableProperty.OverrideDefaultValue<Joystick>(false);
    }

    public double XValue
    {
        get => GetValue(XValueProperty);
        set => SetValue(XValueProperty, value);
    }

    public double YValue
    {
        get => GetValue(YValueProperty);
        set => SetValue(YValueProperty, value);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !IsEnabled) return;
        _dragging = true;
        e.Pointer.Capture(this);
        Update(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_dragging) Update(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        Release();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => Release();

    private void Release()
    {
        if (!_dragging) return;
        _dragging = false;
        XValue = 0;
        YValue = 0;
    }

    private void Update(Point p)
    {
        var radius = Radius;
        if (radius <= 0) return;
        var dx = (p.X - Bounds.Width / 2) / radius;
        var dy = (Bounds.Height / 2 - p.Y) / radius;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length > 1)
        {
            dx /= length;
            dy /= length;
        }

        XValue = Math.Round(dx, 2);
        YValue = Math.Round(dy, 2);
    }

    private double Radius => Math.Min(Bounds.Width, Bounds.Height) / 2 - 18;

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var square = new Rect(center.X - size / 2, center.Y - size / 2, size, size);
        context.DrawRectangle(Background, Border, square, 6, 6);
        context.DrawLine(Cross, new Point(center.X, square.Top + 20), new Point(center.X, square.Bottom - 20));
        context.DrawLine(Cross, new Point(square.Left + 20, center.Y), new Point(square.Right - 20, center.Y));

        DrawLabel(context, "UP", new Point(center.X, square.Top + 4));
        DrawLabel(context, "DOWN", new Point(center.X, square.Bottom - 16));

        var knob = new Point(center.X + XValue * Radius, center.Y - YValue * Radius);
        context.DrawEllipse(_dragging ? KnobActive : Knob, KnobRim, knob, 14, 14);
    }

    private static void DrawLabel(DrawingContext context, string text, Point topCenter)
    {
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 9, Label);
        context.DrawText(formatted, new Point(topCenter.X - formatted.Width / 2, topCenter.Y));
    }
}
