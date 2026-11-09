using Microsoft.Maui.Controls.Shapes;
using Path = Microsoft.Maui.Controls.Shapes.Path;

namespace EbikeMonitor.App.Controls;

/// <summary>
/// 一个线性图标控件：把 <see cref="Icons"/> 里的 24x24 路径画出来，颜色和线宽可调。
///
/// 用 Path 而不是字体/图片：
///   · 字体图标要额外的字体文件，Android 和 Windows 还得各配一次；
///   · PNG 图标在 2 倍屏上发虚，而且改不了颜色（选中/未选中要变色）。
/// Path 是矢量，跟着控件尺寸缩放，描边颜色直接绑，最省事。
/// </summary>
public class Icon : ContentView
{
    public static readonly BindableProperty GlyphProperty = BindableProperty.Create(
        nameof(Glyph), typeof(string), typeof(Icon), string.Empty,
        propertyChanged: (bindable, _, value) => ((Icon)bindable).SetGlyph(value as string));

    public static readonly BindableProperty TintProperty = BindableProperty.Create(
        nameof(Tint), typeof(Color), typeof(Icon), Colors.Black,
        propertyChanged: (bindable, _, value) => ((Icon)bindable).ApplyTint(value as Color));

    public static readonly BindableProperty FilledProperty = BindableProperty.Create(
        nameof(Filled), typeof(bool), typeof(Icon), false,
        propertyChanged: (bindable, _, value) => ((Icon)bindable).ApplyTint(((Icon)bindable).Tint));

    public static readonly BindableProperty ThicknessProperty = BindableProperty.Create(
        nameof(Thickness), typeof(double), typeof(Icon), 2.0,
        propertyChanged: (bindable, _, value) => ((Icon)bindable)._path.StrokeThickness = (double)value);

    private readonly Path _path;

    public Icon()
    {
        _path = new Path
        {
            Aspect = Stretch.Uniform,
            StrokeThickness = 2.0,
            StrokeLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };

        Content = _path;
        WidthRequest = 22;
        HeightRequest = 22;
        HorizontalOptions = LayoutOptions.Center;
        VerticalOptions = LayoutOptions.Center;

        SizeChanged += (_, _) => ResizePath();
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public Color Tint
    {
        get => (Color)GetValue(TintProperty);
        set => SetValue(TintProperty, value);
    }

    /// <summary>实心图标（选中态）。默认是描边。</summary>
    public bool Filled
    {
        get => (bool)GetValue(FilledProperty);
        set => SetValue(FilledProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    private void ResizePath()
    {
        if (Width <= 0 || Height <= 0) return;
        _path.WidthRequest = Width;
        _path.HeightRequest = Height;
    }

    private void ApplyTint(Color? tint)
    {
        tint ??= Colors.Black;

        if (Filled)
        {
            _path.Fill = new SolidColorBrush(tint);
            _path.Stroke = new SolidColorBrush(Colors.Transparent);
            _path.StrokeThickness = 0;
        }
        else
        {
            _path.Fill = new SolidColorBrush(Colors.Transparent);
            _path.Stroke = new SolidColorBrush(tint);
            _path.StrokeThickness = Thickness;
        }
    }

    private void SetGlyph(string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            _path.Data = null;
            return;
        }

        try { _path.Data = (Geometry)new PathGeometryConverter().ConvertFromInvariantString(data)!; }
        catch { _path.Data = null; }
    }
}
