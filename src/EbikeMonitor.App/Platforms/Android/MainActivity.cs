using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace EbikeMonitor.App;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation |
                           ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        RequestNotificationPermission();
        StartMqttService();
    }

    /// <summary>
    /// Android 13（API 33）起，通知必须运行时授权，否则 setOngoing 的前台通知
    /// 和告警通知都会"静默失败"——这是演示现场手机上什么都不弹的头号原因。
    /// </summary>
    private void RequestNotificationPermission()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        RequestPermissions(new[] { "android.permission.POST_NOTIFICATIONS" }, 1001);
    }

    /// <summary>
    /// 启动前台服务维持 MQTT 长连接。没有它，手机一锁屏 / App 一切后台，
    /// 系统就会把 TCP 连接回收，告警直接丢掉。
    /// </summary>
    private void StartMqttService()
    {
        var intent = new Intent(this, typeof(MqttForegroundService));

        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            StartForegroundService(intent);
        else
            StartService(intent);
    }
}
