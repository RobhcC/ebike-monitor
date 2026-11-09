using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EbikeMonitor.App.Services;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.App.ViewModels;

/// <summary>
/// 地图页。轨迹数据在 MonitorHub 里，这里只负责"当前看哪台车"和文案；
/// 真正把点画到 WebView 上是视图层的事（见 MapView.xaml.cs）。
/// </summary>
public sealed partial class MapViewModel : ObservableObject
{
    private readonly MonitorHub _hub;

    // 由 [ObservableProperty] 生成对应的公开属性：
    //   SelectedDeviceId / Status / TrackSummary / HasTrack
    [ObservableProperty]
    private string? _selectedDeviceId;

    [ObservableProperty]
    private string _status = "等待设备上报位置…";

    [ObservableProperty]
    private string _trackSummary = "暂无轨迹";

    [ObservableProperty]
    private bool _hasTrack;

    public MapViewModel(MonitorHub hub)
    {
        _hub = hub;
        _hub.DevicesChanged += () => MainThread.BeginInvokeOnMainThread(RefreshDevices);
        RefreshDevices();
    }

    public ObservableCollection<string> DeviceIds { get; } = new();

    /// <summary>页面收到后去让 WebView 画这条轨迹。</summary>
    public event Action<string?>? TrackRequested;

    public IReadOnlyList<TracePoint> TrackOf(string deviceId) => _hub.TrackOf(deviceId);

    /// <summary>由 [ObservableProperty] 在 SelectedDeviceId 变更后调用。</summary>
    partial void OnSelectedDeviceIdChanged(string? value)
    {
        _hub.SelectedDeviceId = value;
        TrackRequested?.Invoke(value);
    }

    private void RefreshDevices()
    {
        foreach (var device in _hub.Registry.Snapshot())
        {
            if (DeviceIds.Contains(device.Id)) continue;
            DeviceIds.Add(device.Id);
            SelectedDeviceId ??= device.Id;
        }
    }
}
