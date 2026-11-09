using Microsoft.Maui.Graphics;

namespace EbikeMonitor.App.Controls;

/// <summary>
/// 电量圆环。用 GraphicsView 画，不依赖任何图片资源：
/// 底环固定灰色，前景弧长 = 电量百分比，低于 30% 变橙色、低于 15% 变红色。
/// </summary>
public sealed class RingGauge : ContentView
{
    private readonly GraphicsView _canvas;
    private readonly Label _value;
    private readonly Label _unit;
    private double _valuePercent;
    private Color _ringColor = Color.FromArgb("#34C759");

    public RingGauge()
    {
        _canvas = new GraphicsView { Drawable = new RingDrawable(this), HeightRequest = 72, WidthRequest = 72 };

        _value = new Label
        {
            FontSize = 22,
            FontAttributes = FontAttributes.Bold,
            TextColor = Color.FromArgb("#1C1C1E"),
            HorizontalOptions = LayoutOptions.Center,
            CharacterSpacing = -0.5
        };

        _unit = new Label
        {
            Text = "%",
            FontSize = 10,
            TextColor = Color.FromArgb("#8E8E93"),
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, -2, 0, 0)
        };

        var center = new VerticalStackLayout
        {
            Spacing = 0,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Children = { _value, _unit }
        };

        var root = new Grid { Children = { _canvas, center } };
        Content = root;
        HorizontalOptions = LayoutOptions.Start;
    }

    public void Set(double percent, Color? tint)
    {
        _valuePercent = Math.Clamp(percent, 0, 100);
        _ringColor = tint ?? (_valuePercent switch
        {
            < 15 => Color.FromArgb("#FF3B30"),
            < 30 => Color.FromArgb("#FF9500"),
            _ => Color.FromArgb("#34C759")
        });

        _value.Text = _valuePercent < 0 ? "—" : ((int)Math.Round(_valuePercent)).ToString();
        _canvas.Invalidate();
    }

    public void SetUnknown()
    {
        _valuePercent = 0;
        _ringColor = Color.FromArgb("#C7C7CC");
        _value.Text = "—";
        _canvas.Invalidate();
    }

    private sealed class RingDrawable : IDrawable
    {
        private readonly RingGauge _owner;
        public RingDrawable(RingGauge owner) => _owner = owner;

        public void Draw(ICanvas canvas, RectF rect)
        {
            var size = Math.Min(rect.Width, rect.Height);
            var stroke = 7f;
            var inset = stroke / 2 + 1;
            var box = new RectF(
                rect.X + (rect.Width - size) / 2 + inset,
                rect.Y + (rect.Height - size) / 2 + inset,
                size - inset * 2,
                size - inset * 2);

            canvas.StrokeSize = stroke;
            canvas.StrokeColor = Color.FromArgb("#EDEDF0");
            canvas.DrawEllipse(box);

            if (_owner._valuePercent <= 0) return;

            canvas.StrokeColor = _owner._ringColor;
            canvas.StrokeLineCap = LineCap.Round;
            var sweep = (float)(360 * _owner._valuePercent / 100.0);
            canvas.DrawArc(box, -90, -90 + sweep, false, false);
        }
    }
}
