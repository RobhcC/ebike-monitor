
using Microsoft.Maui.Controls;

namespace EbikeMonitor.App.Controls;

/// <summary>
/// 车辆展示控件：左右拖动换角度，双指缩放。
///
/// 为什么不用实时 WebGL：
///   1) 远程桌面 / 虚拟机里 WebGL 走 SwiftShader 软件渲染，MAUI 的 WebView2 会
///      直接把进程带崩（0xC0000274），页面白屏还没法提示；
///   2) 实时 3D 每帧都在烧 CPU，手机上撑不过几分钟；
///   3) 这个界面要展示的东西（车长什么样、什么颜色、在线状态）是静态的，
///      不需要交互式光照。
///
/// 所以：车辆外观由工具离线渲成 24 个角度 × 5 种车漆色的图片打进包，
/// 这里只做「拖动换帧 + 惯性 + 缩放」。不依赖 GPU，打开就有画面。
/// </summary>
public sealed class VehicleShowcase : ContentView
{
    /// <summary>一圈多少帧。24 帧 = 每 15° 一张，拖动手感够细，包体积也可接受。</summary>
    public const int Frames = 24;

    /// <summary>拖动多少像素换一帧。拖满一圈约 620 px。</summary>
    private const double PixelsPerFrame = 26;

    private readonly Image _image;
    private readonly PanGestureRecognizer _pan;
    private readonly PinchGestureRecognizer _pinch;

    /// <summary>
    /// 界面色板传的是十六进制（CommandParameter="#F2F4F8"），而帧文件按颜色名命名，
    /// 这里做一次映射。键必须与 tools/render_vehicle_frames.py 里的 COLORS 保持一致，
    /// 否则 LoadFrame 会拼出不存在的文件名、静默返回 null，表现为一块空白。
    /// </summary>
    private static readonly Dictionary<string, string> PaintToFrame = new()
    {
        ["f2f4f8"] = "white",
        ["3a3a3c"] = "black",
        ["007aff"] = "blue",
        ["ff453a"] = "red",
        ["30d158"] = "green",
    };

    /// <summary>把 #RRGGBB / 颜色名统一成帧文件名使用的颜色名。</summary>
    private static string NormalizePaint(string color)
    {
        var key = color.Trim().TrimStart('#').ToLowerInvariant();
        return PaintToFrame.TryGetValue(key, out var name) ? name : key;
    }

    private int _index;
    private double _velocity;
    private double _zoom = 1;
    private bool _dragging;
    private double _lastX;
    private string _colorKey = "white";
    private IDispatcherTimer? _timer;

    public VehicleShowcase()
    {
        _image = new Image
        {
            Aspect = Aspect.AspectFit,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            BackgroundColor = Colors.Transparent
        };

        _pan = new PanGestureRecognizer();
        _pan.PanUpdated += OnPanUpdated;

        _pinch = new PinchGestureRecognizer();
        _pinch.PinchUpdated += OnPinchUpdated;

        var box = new Grid
        {
            Children = { _image },
            GestureRecognizers = { _pan, _pinch },
            BackgroundColor = Colors.Transparent
        };

        Content = box;
        HorizontalOptions = LayoutOptions.Fill;
        VerticalOptions = LayoutOptions.Fill;

        // 尺寸确定后再加载：构造阶段 AppContext.BaseDirectory 可能还没准备好
        SizeChanged += (_, _) => TryLoad();
    }

    /// <summary>当前角度（度），供界面显示「当前 90°」。</summary>
    public int AngleDegrees => _index * (360 / Frames);

    /// <summary>帧序列是否就位。没就位时页面会显示提示，而不是一块空白。</summary>
    public static bool FramesAvailable
        => Directory.Exists(Path.Combine(AppContext.BaseDirectory, "Images", "Vehicle"));

    /// <summary>排查用：帧目录的完整路径。</summary>
    public static string FramesPath
        => Path.Combine(AppContext.BaseDirectory, "Images", "Vehicle");

    /// <summary>切换到指定车漆色（十六进制或颜色名都行）。</summary>
    public void SetPaint(string colorKey)
    {
        var key = NormalizePaint(colorKey);
        if (key == _colorKey) return;

        _colorKey = key;
        _image.Source = LoadFrame(_index);
    }

    /// <summary>复位到正侧面。</summary>
    public void Reset() => ApplyIndex(0, false);

    private bool _loaded;

    private void TryLoad()
    {
        if (_loaded) return;
        if (Width <= 0 || Height <= 0) return;

        _loaded = true;
        _image.Source = LoadFrame(_index);
    }

    private void ApplyIndex(int index, bool wrap)
    {
        if (wrap)
        {
            index %= Frames;
            if (index < 0) index += Frames;
        }
        else
        {
            index = Math.Clamp(index, 0, Frames - 1);
        }

        if (index == _index) return;
        _index = index;
        _image.Source = LoadFrame(index);
    }

    /// <summary>
    /// 按绝对路径读一帧。不用 "vehicle/xx.jpg" 这种相对名：相对名要靠平台各自的
    /// 资源解析（Android 是 drawable/asset，Windows 是内容根），而这批图是纯内容文件，
    /// 绝对路径在两边行为一致，也更好排查（文件不在就是不在，不会静默失败）。
    /// </summary>
    private ImageSource? LoadFrame(int index)
    {
        var name = $"Vehicle/{_colorKey}_{index:00}.png";
        var path = Path.Combine(AppContext.BaseDirectory, "Images",
                                name.Replace('/', Path.DirectorySeparatorChar));

        if (!File.Exists(path)) return null;

        try { return ImageSource.FromFile(path); }
        catch { return null; }
    }

    private void EnsureTimer()
    {
        if (_timer is not null) return;

        _timer = Application.Current?.Dispatcher.CreateTimer();
        if (_timer is null) return;

        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += (_, _) =>
        {
            if (Math.Abs(_velocity) < 0.02)
            {
                _timer.Stop();
                return;
            }

            _velocity *= 0.94;
            ApplyIndex((int)Math.Round(_index + _velocity), true);
        };
    }

    private void OnPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _dragging = true;
                _velocity = 0;
                _lastX = 0;
                EnsureTimer();
                _timer?.Stop();
                break;

            case GestureStatus.Running:
                if (!_dragging) return;

                var dx = e.TotalX - _lastX;
                _lastX = e.TotalX;

                var step = dx / PixelsPerFrame;
                _velocity = step;
                ApplyIndex((int)Math.Round(_index + step), true);
                break;

            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                _dragging = false;
                if (_timer is not null && Math.Abs(_velocity) > 0.4) _timer.Start();
                break;
        }
    }

    private void OnPinchUpdated(object? sender, PinchGestureUpdatedEventArgs e)
    {
        switch (e.Status)
        {
            case GestureStatus.Started:
                EnsureTimer();
                _timer?.Stop();
                break;

            case GestureStatus.Running:
                _zoom = Math.Clamp(_zoom * e.Scale, 1, 3);
                _image.Scale = _zoom;
                break;

            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                _zoom = 1;
                _image.Scale = 1;
                break;
        }
    }
}
