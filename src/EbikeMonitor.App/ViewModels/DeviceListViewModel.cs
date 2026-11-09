using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EbikeMonitor.App.Services;
using EbikeMonitor.Core.Geo;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.App.ViewModels;

/// <summary>一行设备。做成不可变 record，界面每次换整行，绑定不会丢。</summary>
public sealed record DeviceRow(
    string Id,
    bool Online,
    string Status,
    string Battery,
    string Position,
    string Updated,
    string Accuracy,
    int BatteryPercent,
    string Signal,
    string Source,
    bool Selected = false,
    int Index = 0,
    ICommand? Select = null)
{
    public bool ShowDivider => Index > 0;
    public string OnlineText => Online ? "在线" : "离线";

    public Color OnlineColor => Online ? Color.FromArgb("#34C759") : Color.FromArgb("#C7C7CC");

    public string StatusText => DeviceStatus.ToChinese(Status);

    public Color StatusColor => Status switch
    {
        DeviceStatus.Alarm => Color.FromArgb("#FF3B30"),
        DeviceStatus.Suspect => Color.FromArgb("#FF9500"),
        DeviceStatus.Armed => Color.FromArgb("#007AFF"),
        DeviceStatus.LowBat => Color.FromArgb("#FF9500"),
        DeviceStatus.Offline => Color.FromArgb("#8E8E93"),
        _ => Color.FromArgb("#8E8E93")
    };

    public Color StatusBackground => Status switch
    {
        DeviceStatus.Alarm => Color.FromArgb("#FFEBEA"),
        DeviceStatus.Suspect => Color.FromArgb("#FFF4E5"),
        DeviceStatus.Armed => Color.FromArgb("#E9F1FF"),
        _ => Color.FromArgb("#EFEFF4")
    };

    public string BatteryText => BatteryPercent < 0 ? "电量 —" : $"电量 {BatteryPercent}%";

    public string Subtitle => $"{StatusText} · {BatteryText} · {Accuracy}";

    public string Detail => $"{Position} · {Updated}";

    public string SelectedText => Selected ? "✓" : "";

    public Color SelectedColor => Selected ? Color.FromArgb("#007AFF") : Colors.Transparent;
}

/// <summary>设备页：连接管理 + 设备列表 + 下行命令。</summary>
public sealed partial class DeviceListViewModel : ObservableObject
{
    private readonly MonitorHub _hub;
    private readonly Dictionary<string, int> _rowIndex = new(StringComparer.Ordinal);

    // 下面这几个字段由 [ObservableProperty] 生成对应的公开属性：
    //   Host / Port / ConnectionState / IsConnecting / SelectedDeviceId
    [ObservableProperty]
    private string _host = "";

    [ObservableProperty]
    private string _port = "";

    [ObservableProperty]
    private string _connectionState = "未连接";

    [ObservableProperty]
    private bool _isConnecting;

    [ObservableProperty]
    private string? _selectedDeviceId;

    private DeviceRow? _selectedRow;

    public DeviceListViewModel(MonitorHub hub)
    {
        _hub = hub;
        Host = hub.Host;
        Port = hub.Port.ToString();

        _hub.DevicesChanged += () => MainThread.BeginInvokeOnMainThread(Refresh);
        _hub.ConnectionChanged += (connected, reason) =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ConnectionState = connected ? "已连接" : $"连接断开：{reason}";
                OnPropertyChanged(string.Empty);
            });

        Refresh();
    }

    public ObservableCollection<DeviceRow> Devices { get; } = new();

    /// <summary>连接过程中：按钮禁用 + 变灰 + 文案改成"连接中…"。</summary>
    public bool IsConnectEnabled => !IsConnecting;

    public string ConnectButtonText => IsConnecting ? "连接中…" : "连接";

    /// <summary>
    /// 连接中显示灰色，其余时候是主色。用绑定而不是 VisualStateManager，
    /// 因为 VSM 在 Button 上会覆盖样式里的配色，排查起来很麻烦。
    /// </summary>
    public Color ConnectButtonColor =>
        IsConnecting ? Color.FromArgb("#C7C7CC") : Color.FromArgb("#007AFF");

    /// <summary>有设备数据才允许下发命令。</summary>
    public bool CanSendCommand => Devices.Count > 0 && !IsConnecting;

    /// <summary>点选设备：换选中项并重画整行（行是不可变 record）。</summary>
    public DeviceRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!SetProperty(ref _selectedRow, value)) return;
            if (value is null) return;
            SelectedDeviceId = value.Id;
            _hub.SelectedDeviceId = value.Id;
            Refresh();
        }
    }

    public string Summary => Devices.Count == 0
        ? "还没有设备上线"
        : $"{Devices.Count} 台设备 · {Devices.Count(d => d.Online)} 台在线";

    public string ConnectionHint => ConnectionState switch
    {
        "未连接" => "点「连接」后才会收到设备上报",
        _ when ConnectionState.StartsWith("连接断开") => ConnectionState,
        _ => ConnectionState
    };

    public bool HasDevices => Devices.Count > 0;

    public bool HasNoDevices => Devices.Count == 0;

    public string ConnectionShort => ConnectionState switch
    {
        "已连接" => "已连接",
        _ when ConnectionState.StartsWith("正在连接") => "连接中…",
        _ when ConnectionState.StartsWith("连接断开") => "已断开",
        _ => "未连接"
    };

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
        {
            ConnectionState = "端口不合法";
            return;
        }

        if (IsConnecting) return;

        IsConnecting = true;
        ConnectionState = $"正在连接 {Host.Trim()}:{port} …";

        try
        {
            var result = await _hub.ConnectAsync(Host.Trim(), port);
            ConnectionState = result.Message;
        }
        catch (Exception ex)
        {
            ConnectionState = $"连接失败：{ex.Message}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    private Task DisconnectAsync() => _hub.DisconnectAsync();

    [RelayCommand]
    private void Select(DeviceRow? row)
    {
        if (row is null) return;
        SelectedDeviceId = row.Id;
        _hub.SelectedDeviceId = row.Id;
        Refresh();
    }

    [RelayCommand]
    private async Task SendAsync(string command)
    {
        var deviceId = SelectedDeviceId ?? Devices.FirstOrDefault()?.Id;

        if (string.IsNullOrEmpty(deviceId))
        {
            ConnectionState = "还没有设备，先点「连接」并确认 TestBroker / 模拟器在运行";
            return;
        }

        ConnectionState = $"正在下发 {Commands.ToChinese(command)} 给 {deviceId} …";

        try
        {
            var ok = await _hub.SendCommandAsync(deviceId, command);
            ConnectionState = ok
                ? $"已下发 {Commands.ToChinese(command)} 给 {deviceId}，等待设备回执"
                : "下发失败：未连接。先点「连接」";
        }
        catch (Exception ex)
        {
            ConnectionState = $"下发异常：{ex.Message}";
        }
    }

    public void Refresh()
    {
        var selectedId = SelectedDeviceId ?? _hub.SelectedDeviceId;

        foreach (var device in _hub.Registry.Snapshot())
        {
            var row = ToRow(device, device.Id == selectedId, _rowIndex.TryGetValue(device.Id, out var existing) ? existing : Devices.Count);

            if (_rowIndex.TryGetValue(device.Id, out var index) && index < Devices.Count)
            {
                Devices[index] = row;
            }
            else
            {
                _rowIndex[device.Id] = Devices.Count;
                Devices.Add(row);
                SelectedDeviceId ??= device.Id;
                _hub.SelectedDeviceId ??= device.Id;
            }
        }

        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(CanSendCommand));
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(ConnectionShort));
        OnPropertyChanged(nameof(ConnectionHint));
        OnPropertyChanged(nameof(IsConnectEnabled));
        OnPropertyChanged(nameof(ConnectButtonText));
        OnPropertyChanged(nameof(ConnectButtonColor));
    }

    private DeviceRow ToRow(DeviceView device, bool selected, int index)
    {
        // 界面显示用 GCJ-02（高德/腾讯底图），存的是 WGS-84 原始值
        var position = "—";
        if (device.HasPosition)
        {
            var (lat, lon) = CoordTransform.Wgs84ToGcj02(device.Lat, device.Lon);
            position = $"{lat:F5}, {lon:F5}";
        }

        var updated = device.LastSeen == default
            ? "—"
            : device.LastSeen.LocalDateTime.ToString("HH:mm:ss");

        var source = device.Src switch
        {
            PosSource.Dr => "IMU 推算",
            PosSource.Cache => "缓存补传",
            _ => "GNSS 定位"
        };

        return new DeviceRow(
            device.Id,
            device.Online,
            device.Status,
            device.Battery < 0 ? "—" : $"{device.Battery}%",
            position,
            updated,
            device.HasPosition ? $"±{device.Acc:F1} m" : "—",
            device.Battery,
            device.Csq < 0 ? "—" : $"CSQ {device.Csq}",
            source,
            selected,
            index,
            SelectCommand);
    }
}
