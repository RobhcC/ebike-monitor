using EbikeMonitor.App.Services;
using EbikeMonitor.App.Views;

namespace EbikeMonitor.App;

/// <summary>
/// 应用根对象。
///
/// 注意这里没有 App.xaml：全局样式不通过 App.xaml 的 MergedDictionaries 挂载，
/// 而是在构造函数里直接把 IOSTheme 合并进 Current.Resources。
/// 少一个 XAML 编译产物，也就少一类"资源键在某个平台上悄悄失效"的问题。
///
/// ⚠ 必须在【构造函数】里装，不能放到 <see cref="OnStart"/>：
///   MAUI 的启动顺序是 CreateWindow() → OnStart()，而 CreateWindow() 里就要
///   ServiceHelper.Get&lt;MainView&gt;()，MainView.xaml 会连带解析 4 个子视图。
///   这些视图根节点上的 {StaticResource GroupBg} 在解析时刻就要在
///   Application.Current.Resources 里找到键——那时 OnStart 还没执行，
///   于是抛 XamlParseException: StaticResource not found for key GroupBg。
///   构造函数是唯一早于 CreateWindow() 的挂载点，等价于 App.xaml 的 InitializeComponent()。
/// </summary>
public partial class App : Application
{
    private static readonly string CrashFile = Path.Combine(Path.GetTempPath(), "ebapp-crash.txt");

    public App()
    {
        // 全局样式：任何页面/视图被创建之前，键必须已经可用（见类注释）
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
            throw;   // 样式装不上就别继续了，否则后面每个视图都会连报同一个错
        }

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

    // 这里不再覆写 OnStart()：它比 CreateWindow() 晚，装资源已经来不及。
    // 全局样式的挂载点见构造函数。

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
