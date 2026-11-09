using EbikeMonitor.App.Services;
using EbikeMonitor.App.Views;

namespace EbikeMonitor.App;

/// <summary>
/// 应用根对象。
///
/// 注意这里没有 App.xaml：全局样式不通过 App.xaml 的 MergedDictionaries 挂载，
/// 而是在 <see cref="OnStart"/> 里直接把 IOSTheme 合并进 Current.Resources。
/// 少一个 XAML 编译产物，也就少一类"资源键在某个平台上悄悄失效"的问题。
/// </summary>
public partial class App : Application
{
    private static readonly string CrashFile = Path.Combine(Path.GetTempPath(), "ebapp-crash.txt");

    public App()
    {
        // 临时诊断：把未处理异常写到文件里（WinUI 崩溃默认什么都不打印）
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { File.WriteAllText(CrashFile, e.ExceptionObject?.ToString() ?? "unknown"); }
            catch { /* ignore */ }
        };
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        try
        {
            var page = ServiceHelper.Get<MainView>();

            return new Window(page)
            {
                Title = "电动车卫士",
                Width = 440,
                Height = 920,
                MinimumWidth = 380,
                MinimumHeight = 640
            };
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(CrashFile, "CreateWindow: " + ex); } catch { /* ignore */ }
            throw;
        }
    }

    protected override void OnStart()
    {
        // 全局样式：直接合并进当前 Resources，等价于 App.xaml 里的 MergedDictionaries
        try
        {
            Resources = new ResourceDictionary
            {
                MergedDictionaries = { new Themes.IOSTheme() }
            };
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(CrashFile, "Themes: " + ex); } catch { /* ignore */ }
        }
    }

    protected override void OnSleep()
    {
        // 页面切到后台不等于断开：真正的连接由前台服务维持
        base.OnSleep();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _ = ServiceHelper.Get<MonitorHub>().EnsureStartedAsync();
    }
}
