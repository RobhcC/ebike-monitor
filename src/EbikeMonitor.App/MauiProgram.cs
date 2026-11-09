using EbikeMonitor.App.Services;
using EbikeMonitor.App.ViewModels;
using EbikeMonitor.App.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;

namespace EbikeMonitor.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();

        builder.UseMauiApp<App>();

        // 注意：不要替换 Button 的平台控件来实现"手型光标"。
        // MAUI 的 Windows ButtonHandler 会创建 MauiButton（它负责文本渲染和尺寸测量），
        // 直接换成裸 WinUI Button 会导致按钮没有文字、宽度塌陷。
        // 需要光标效果时，改用 PointerEntered 事件在现有控件上设置，
        // 不要在 handler 层面替换控件类型。

        // 全局单例：整个 App 只有一个 MQTT 连接、一份设备表
        builder.Services.AddSingleton<MonitorHub>();
        builder.Services.AddSingleton<VehicleViewModel>();
        builder.Services.AddSingleton<DeviceListViewModel>();
        builder.Services.AddSingleton<MapViewModel>();
        builder.Services.AddSingleton<AlarmViewModel>();

        builder.Services.AddSingleton<MainView>();

        var app = builder.Build();

        // 页面用参数化构造函数会被 XAML 的 DataTemplate 绕开，
        // 所以这里提供一个轻量服务定位器，页面里 ServiceHelper.Get<T>() 即可。
        ServiceHelper.Services = app.Services;

        return app;
    }
}

public static class ServiceHelper
{
    public static IServiceProvider Services { get; set; } = null!;

    public static T Get<T>() where T : notnull => Services.GetRequiredService<T>();
}
