using System.Globalization;
using System.Text;
using EbikeMonitor.App.Services;
using EbikeMonitor.App.ViewModels;
using EbikeMonitor.Core.Geo;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.App.Views;

public partial class MapView : ContentView
{
    private readonly MonitorHub _hub;
    private readonly MapViewModel _vm;
    private bool _mapReady;
    private bool _loading;
    private string? _drawnDevice;

    public MapView()
    {
        InitializeComponent();

        _hub = ServiceHelper.Get<MonitorHub>();
        _vm = ServiceHelper.Get<MapViewModel>();
        BindingContext = _vm;

        _vm.TrackRequested += deviceId =>
            MainThread.BeginInvokeOnMainThread(async () => await DrawTrackAsync(deviceId));

        _hub.PositionArrived += point =>
            MainThread.BeginInvokeOnMainThread(async () => await OnPositionAsync(point));

        _hub.DevicesChanged += () =>
            MainThread.BeginInvokeOnMainThread(async () => await RefreshMarkersAsync());

        // 隐藏状态下 WebView 尺寸是 0，此时导航会让 WebView2 崩溃；
        // 等布局完成、真正有尺寸之后再加载地图。
        SizeChanged += (_, _) => TryLoadMap();
    }

    public void OnActivated()
    {
        TryLoadMap();

        if (_mapReady)
        {
            _ = RefreshMarkersAsync();
            _ = DrawTrackAsync(_vm.SelectedDeviceId ?? _hub.SelectedDeviceId);
        }
    }

    private void TryLoadMap()
    {
        if (_mapReady || _loading) return;
        if (Width <= 0 || Height <= 0) return;
        _ = LoadMapAsync();
    }

    private async Task LoadMapAsync()
    {
        _loading = true;
        try
        {
            var html = await WebAssets.LoadHtmlAsync("map.html");
            MapWeb.Source = new HtmlWebViewSource { Html = html, BaseUrl = "https://localhost" };
            _mapReady = true;

            await RefreshMarkersAsync();
            await DrawTrackAsync(_vm.SelectedDeviceId ?? _hub.SelectedDeviceId);
        }
        catch (Exception ex)
        {
            var page = Application.Current?.Windows.FirstOrDefault()?.Page;
            if (page is not null) await page.DisplayAlert("地图加载失败", ex.Message, "知道了");
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task OnPositionAsync(TracePoint point)
    {
        if (!_mapReady) return;
        if (!IsVisible) return;
        if (_vm.SelectedDeviceId is not null && point.Id != _vm.SelectedDeviceId) return;

        var device = _hub.Registry.Get(point.Id);
        await CallJsAsync(UpsertScript(point, device));
    }

    private async Task RefreshMarkersAsync()
    {
        if (!_mapReady) return;

        // 1 秒内的多次刷新合并成一次，避免把 WebView 的 JS 通道打爆
        await Task.Delay(50);

        foreach (var device in _hub.Registry.Snapshot())
        {
            if (!device.HasPosition) continue;

            var point = new TracePoint
            {
                Id = device.Id, Lat = device.Lat, Lon = device.Lon,
                Acc = device.Acc, Src = device.Src, Conf = device.Conf
            };
            await CallJsAsync(UpsertScript(point, device));
        }
    }

    private string UpsertScript(TracePoint point, Core.Models.DeviceView? device)
    {
        // 界面用 GCJ-02（高德底图），存储与上报仍是 WGS-84
        var (lat, lon) = CoordTransform.Wgs84ToGcj02(point.Lat, point.Lon);
        var online = device?.Online ?? true;
        var status = device?.Status ?? DeviceStatus.Armed;

        return "window.upsert('" + Escape(point.Id) + "'," +
               F(lat) + "," + F(lon) + "," + F(point.Acc) + "," +
               (online ? "true" : "false") + ",'" + Escape(status) + "')";
    }

    private async Task DrawTrackAsync(string? deviceId)
    {
        if (!_mapReady || string.IsNullOrEmpty(deviceId)) return;

        var points = _vm.TrackOf(deviceId);
        if (points.Count == 0)
        {
            _vm.TrackSummary = "暂无轨迹";
            return;
        }

        // 抽稀：上万个点直接丢给 WebView 会卡死
        var simplified = GeoMath.Simplify(points, 1.5);
        if (simplified.Count > 2000) simplified = simplified.Take(2000).ToList();

        var packed = new StringBuilder();
        foreach (var p in simplified)
        {
            var (lat, lon) = CoordTransform.Wgs84ToGcj02(p.Lat, p.Lon);
            packed.Append(F(lat)).Append(',').Append(F(lon)).Append(',').Append(p.Src).Append(';');
        }

        _drawnDevice = deviceId;
        await CallJsAsync($"window.setTrack('{Escape(deviceId)}','{packed}')");
        await CallJsAsync($"window.focus('{Escape(deviceId)}')");

        _vm.TrackSummary = $"{deviceId} · {points.Count} 点（抽稀后 {simplified.Count}）";
    }

    private async Task CallJsAsync(string script)
    {
        try { await MapWeb.EvaluateJavaScriptAsync(script); }
        catch { /* 页面还没加载完或正在切页，忽略即可 */ }
    }

    private static string F(double value) => value.ToString("F6", CultureInfo.InvariantCulture);

    private static string Escape(string value) => value.Replace("'", "\\'");

    private async void OnRedrawTrack(object? sender, EventArgs e)
        => await DrawTrackAsync(_vm.SelectedDeviceId ?? _drawnDevice);

    private async void OnCenter(object? sender, EventArgs e)
    {
        if (_mapReady && _vm.SelectedDeviceId is not null)
            await CallJsAsync($"window.focus('{Escape(_vm.SelectedDeviceId)}')");
    }
}
