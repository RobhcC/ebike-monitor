namespace EbikeMonitor.App.WinUI;

/// <summary>
/// Windows 端入口。因为是 WindowsPackageType=None（非打包模式），
/// 直接生成 exe，答辩时双击即可演示，不需要 MSIX 签名。
/// </summary>
public partial class App : MauiWinUIApplication
{
    private static readonly string CrashFile =
        Path.Combine(Path.GetTempPath(), "ebapp-winui-crash.txt");

    public App()
    {
        InitializeComponent();

        // WinUI 层的未处理异常（XAML 解析错误、资源字典缺失、COM 初始化失败等）
        // 不会经过 AppDomain.CurrentDomain.UnhandledException，
        // 表现出来就是"窗口一闪就没了、什么都没有"。挂上这个才能拿到真正的异常。
        UnhandledException += (_, e) =>
        {
            try
            {
                File.WriteAllText(CrashFile,
                    $"Message: {e.Message}{Environment.NewLine}{Environment.NewLine}{e.Exception}");
            }
            catch
            {
                // 连写日志都失败就算了，不能因为诊断代码把进程再搞崩一次
            }
        };
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
