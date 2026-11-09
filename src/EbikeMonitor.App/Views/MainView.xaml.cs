using EbikeMonitor.App.Controls;
using EbikeMonitor.App.Services;

namespace EbikeMonitor.App.Views;

/// <summary>
/// 应用根页面：4 个内容页 + 一条自己画的 iOS 底部标签栏。
///
/// 没有用 Shell：Shell 在 Windows 上会把 TabBar 渲染成顶部的 NavigationView，
/// 而且没法做「选中变蓝 + 图标 + 小字」这套 iOS 观感。这里所有页面常驻内存，
/// 切换只是改 IsVisible —— 好处是 WebView（地图/3D）不会每次切页都重新加载。
/// </summary>
public partial class MainView : ContentPage
{
    private int _current = -1;

    public MainView()
    {
        InitializeComponent();

        Tabs.Configure(
            new TabDefinition("车辆", Icons.Bike, "vehicle"),
            new TabDefinition("地图", Icons.Map, "map"),
            new TabDefinition("告警", Icons.Bell, "alarm"),
            new TabDefinition("设备", Icons.Smartphone, "device"));

        Tabs.SelectionChanged += (_, index) => Show(index);

        // 车辆页点「轨迹」直接跳到地图页
        Vehicle.TrackRequested += (_, _) => Tabs.Select(1);

        // 调试/截图用：EBAPP_TAB=0..3 直接打开对应标签页
        var start = int.TryParse(Environment.GetEnvironmentVariable("EBAPP_TAB"), out var tab)
            ? Math.Clamp(tab, 0, 3)
            : 0;

        _current = start;
        ApplyVisibility(start);
        Activate(start);

        // App 一起来就按上次的地址尝试连接，用户不用手动点
        _ = ServiceHelper.Get<MonitorHub>().EnsureStartedAsync();
    }

    private void ApplyVisibility(int index)
    {
        Vehicle.IsVisible = index == 0;
        Map.IsVisible = index == 1;
        Alarm.IsVisible = index == 2;
        Device.IsVisible = index == 3;
    }

    private void Show(int index)
    {
        if (index == _current) return;

        _current = index;
        ApplyVisibility(index);
        Activate(index);
    }

    private void Activate(int index)
    {
        switch (index)
        {
            case 0: Vehicle.OnActivated(); break;
            case 1: Map.OnActivated(); break;
            case 2: Alarm.OnActivated(); break;
            case 3: Device.OnActivated(); break;
        }
    }
}
