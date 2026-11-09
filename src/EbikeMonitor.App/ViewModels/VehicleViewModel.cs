using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EbikeMonitor.App.Services;
using EbikeMonitor.Core.Geo;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.App.ViewModels;

/// <summary>
/// 车辆页（3D 首页）的 ViewModel。
///
/// 数据流：MonitorHub（唯一 MQTT 连接 + 设备表）→ 这里 → 界面。
/// 界面不直接碰网络，所以"连接断了界面还在""切后台再回来状态还在"都不用额外写代码。
/// </summary>
public sealed partial class VehicleViewModel : ObservableObject
{
    private readonly MonitorHub _hub;
    private DeviceView? _device;

    // 轨迹文案有 3 秒节流：轨迹点可能每秒来好几个，没必要每次都重算长度
    private DateTime _trackStamp = DateTime.MinValue;
    private string _trackText = "暂无轨迹";
    private string _address = "等待定位";

    public VehicleViewModel(MonitorHub hub)
    {
        _hub = hub;

        _hub.DevicesChanged += () => MainThread.BeginInvokeOnMainThread(Refresh);
        _hub.PositionArrived += _ => MainThread.BeginInvokeOnMainThread(Refresh);

        Refresh();
    }

    /// <summary>3D 页面需要跟着刷新的信号（设备切换/在线状态变化）。</summary>
    public event Action? HeroChanged;

    public bool HasDevice => _device is not null;

    public string DeviceId => _device?.Id ?? "EB001";

    public string DeviceName => _device?.Id ?? "我的电动车";

    public string OnlineText => _device is null ? "等待终端" : _device.Online ? "在线" : "离线";

    public Color OnlineColor => _device is null
        ? Color.FromArgb("#8E8E93")
        : _device.Online ? Color.FromArgb("#34C759") : Color.FromArgb("#C7C7CC");

    public Color OnlineBackground => _device is null
        ? Color.FromArgb("#EFEFF4")
        : _device.Online ? Color.FromArgb("#E8F8EC") : Color.FromArgb("#EFEFF4");

    public bool IsAlarm => _device?.Status == DeviceStatus.Alarm;

    public string StatusText => _device is null
        ? "未连接"
        : _device.Online ? DeviceStatus.ToChinese(_device.Status) : "离线";

    public Color StatusColor => _device?.Status switch
    {
        DeviceStatus.Alarm => Color.FromArgb("#FF3B30"),
        DeviceStatus.Suspect => Color.FromArgb("#FF9500"),
        DeviceStatus.Armed => Color.FromArgb("#007AFF"),
        DeviceStatus.LowBat => Color.FromArgb("#FF9500"),
        _ => Color.FromArgb("#8E8E93")
    };

    public bool IsArmed => _device?.Armed ?? false;

    public string StatusHint => _device is null
        ? "启动终端或模拟器后这里会实时更新"
        : _device.Armed ? "移动侦测已开启" : "移动侦测已关闭";

    public string StatusGlyph => IsArmed ? Controls.Icons.LockKeyhole : Controls.Icons.LockKeyholeOpen;

    public Color StatusBackground => IsArmed ? Color.FromArgb("#E9F1FF") : Color.FromArgb("#EFEFF4");

    public double BatteryPercent => _device?.Battery ?? -1;

    public bool HasBattery => BatteryPercent >= 0;

    public string BatteryText => HasBattery ? $"{BatteryPercent}%" : "—";

    public string BatteryHint => HasBattery
        ? BatteryPercent switch
        {
            < 15 => "电量过低",
            < 30 => "建议尽快充电",
            _ => "续航正常"
        }
        : "尚未上报";

    /// <summary>地址栏文案。有定位时显示 GCJ-02 坐标，否则显示提示。</summary>
    public string Address
    {
        get => _address;
        private set => SetProperty(ref _address, value);
    }

    public string Coordinates => _device is { HasPosition: true }
        ? FormatCoord(_device)
        : "还没收到定位";

    public string PositionMeta => _device is { HasPosition: true }
        ? $"{SourceText} · 精度 ±{_device.Acc:F1} m"
        : "—";

    public string SourceText => _device?.Src switch
    {
        PosSource.Dr => "IMU 推算",
        PosSource.Cache => "缓存补传",
        _ => "GNSS 定位"
    };

    public string UpdatedText
    {
        get
        {
            if (_device is null || _device.LastSeen == default) return "—";
            var delta = DateTimeOffset.Now - _device.LastSeen;
            if (delta.TotalSeconds < 60) return $"{Math.Max(0, (int)delta.TotalSeconds)} 秒前";
            if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes} 分钟前";
            return _device.LastSeen.LocalDateTime.ToString("HH:mm");
        }
    }

    public string SignalText => _device is { Csq: >= 0 } ? $"信号 {_device.Csq}/31" : "信号 —";

    public string VersionText => string.IsNullOrWhiteSpace(_device?.Version) ? "固件 —" : $"固件 {_device.Version}";

    public string TrackText
    {
        get => _trackText;
        private set => SetProperty(ref _trackText, value);
    }

    public string AlarmText => _device?.LastAlarmType is { } type
        ? AlarmTypes.ToChinese(type)
        : "无";

    public string AlarmHint => _device?.LastAlarmAt is { } at
        ? $"{at.LocalDateTime:MM-dd HH:mm} · 共 {_device.AlarmCount} 次"
        : "设防后自动记录";

    public bool HasAlarm => _device?.LastAlarmType is not null;

    public string AlarmGlyph => _device?.LastAlarmType switch
    {
        AlarmTypes.Move => Controls.Icons.Navigation,
        AlarmTypes.Lift => Controls.Icons.ArrowUpRight,
        AlarmTypes.Fall => Controls.Icons.TriangleAlert,
        AlarmTypes.Fence => Controls.Icons.Route,
        AlarmTypes.BatLow => Controls.Icons.BatteryLow,
        AlarmTypes.Tamper => Controls.Icons.ShieldAlert,
        null => Controls.Icons.Bell,
        _ => Controls.Icons.CircleAlert
    };

    /// <summary>
    /// 全量刷新。绝大多数属性都是从 <see cref="_device"/> 现算的，
    /// 没法逐个点名，所以这里一次性通知所有属性。
    /// </summary>
    public void Refresh()
    {
        var device = _hub.SelectedDevice;

        if (device is null)
        {
            var snapshot = _hub.Registry.Snapshot();
            if (snapshot.Count > 0)
            {
                _hub.SelectedDeviceId ??= snapshot[0].Id;
                device = snapshot[0];
            }
        }

        var deviceChanged = !ReferenceEquals(device, _device) || device?.Id != _device?.Id;
        _device = device;

        Address = device is { HasPosition: true }
            ? FormatCoord(device)
            : "等待定位";

        RefreshTrack(device);

        // 一次性通知全部界面属性：属性多、又都是从同一份设备视图推导出来的，
        // 逐个 OnPropertyChanged 既啰嗦又容易漏。
        OnPropertyChanged(string.Empty);

        if (deviceChanged) HeroChanged?.Invoke();
    }

    private void RefreshTrack(DeviceView? device)
    {
        if (device is null)
        {
            TrackText = "暂无轨迹";
            return;
        }

        if (DateTime.UtcNow - _trackStamp < TimeSpan.FromSeconds(3)) return;
        _trackStamp = DateTime.UtcNow;

        var points = _hub.TrackOf(device.Id);
        if (points.Count < 2)
        {
            TrackText = "暂无轨迹";
            return;
        }

        var meters = GeoMath.TrackLengthMeters(points);
        TrackText = meters >= 1000
            ? $"{meters / 1000:F2} km · {points.Count} 点"
            : $"{meters:F0} m · {points.Count} 点";
    }

    // [RelayCommand] 会为每个方法生成 <方法名>Command：
    //   Arm()   → ArmCommand
    //   Disarm()→ DisarmCommand
    //   Locate()→ LocateCommand
    // 生成的命令带 CanExecute（有设备时才可用）和 async void 异常兜底。

    [RelayCommand]
    private Task Arm() => SendAsync(Commands.Arm);

    [RelayCommand]
    private Task Disarm() => SendAsync(Commands.Disarm);

    [RelayCommand]
    private Task Locate() => SendAsync(Commands.Locate);

    private async Task SendAsync(string command)
    {
        var deviceId = _device?.Id;
        if (string.IsNullOrEmpty(deviceId)) return;

        try { await _hub.SendCommandAsync(deviceId, command); }
        catch { /* 界面不因为一条下行失败而中断 */ }
    }

    private static string FormatCoord(DeviceView device)
    {
        var (lat, lon) = CoordTransform.Wgs84ToGcj02(device.Lat, device.Lon);
        return $"{lat:F5}°N, {lon:F5}°E";
    }
}
