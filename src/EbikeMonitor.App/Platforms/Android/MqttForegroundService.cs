using Android.App;
using Android.Content;
using Android.OS;

namespace EbikeMonitor.App;

/// <summary>
/// 前台服务：给系统一个"我正在干正事"的常驻通知，换取进程不被后台回收。
///
/// 为什么必须有它：
///   Android 从 8.0 起对后台进程做了严格限制，App 切到后台几分钟后
///   系统就会冻结甚至杀掉进程，TCP 连接随之断开。对"防盗报警"这种
///   要求秒级可达的场景，这是致命的。
///
/// 注意 Android 14（API 34）起必须在清单里声明 foregroundServiceType，
/// Android 15 起禁止从 BOOT_COMPLETED 启动 dataSync 类型的前台服务，
/// 所以本项目的策略是"用户打开 App 后常驻"，而不是承诺开机自启。
/// </summary>
[Service(Exported = false, ForegroundServiceType = Android.Content.PM.ForegroundService.TypeDataSync)]
public class MqttForegroundService : Service
{
    public const string ChannelId = "ebike_connection";
    public const int NotificationId = 1001;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        CreateChannel();

        var notification = BuildNotification();

        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, notification, Android.Content.PM.ForegroundService.TypeDataSync);
        else
            StartForeground(NotificationId, notification);

        // Sticky：被系统杀掉后尽量重启，但不要依赖它——真正的可靠性靠
        // cleanSession=false 的离线消息补发。
        return StartCommandResult.Sticky;
    }

    private void CreateChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;

        var manager = (NotificationManager?)GetSystemService(NotificationService);
        if (manager is null) return;

        var channel = new NotificationChannel(ChannelId, "后台连接", NotificationImportance.Low)
        {
            Description = "保持与服务器的长连接，确保异常移动告警能及时送达"
        };

        manager.CreateNotificationChannel(channel);
    }

    private Notification BuildNotification()
    {
        var launchIntent = new Intent(this, typeof(MainActivity));
        launchIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);

        var pendingIntent = PendingIntent.GetActivity(
            this, 0, launchIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        // 带 channelId 的构造函数是 API 26 才有的；更低的版本没有通知渠道概念，
        // 只能走单参构造（渠道由 CreateChannel 在 26+ 上创建）。
        Notification.Builder builder;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            builder = new Notification.Builder(this, ChannelId);
        else
            builder = new Notification.Builder(this);

        builder.SetContentTitle("电动车卫士运行中")
            .SetContentText("正在守护车辆，发生异常移动会立即通知你")
            // 用系统内置图标，避免 mipmap 资源名对不上导致编译失败；
            // 换成自己的图标时改成 Resource.Mipmap.appicon 即可。
            .SetSmallIcon(Android.Resource.Drawable.IcDialogInfo)
            .SetOngoing(true)
            .SetContentIntent(pendingIntent);

        return builder.Build()!;
    }
}
