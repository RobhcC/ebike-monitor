using System.Text;
using EbikeMonitor.Core.App;
using EbikeMonitor.Core.Cli;
using EbikeMonitor.Core.Geo;
using EbikeMonitor.Core.Models;
using EbikeMonitor.Core.Mqtt;
using EbikeMonitor.Core.Storage;

namespace EbikeMonitor.Probe;

/// <summary>
/// 控制台版上位机 —— 在 MAUI 界面之前，先用它把整条链路验证通。
/// 它和手机 App 用的是同一套 Core：同样的协议、同样的去重、同样的坐标转换。
/// 联调时这个工具比手机方便得多：能看原始报文，能一键下发命令。
/// </summary>
internal static class Program
{
    private static readonly object ConsoleLock = new();
    private static readonly DeviceRegistry Registry = new();
    private static JsonlTraceLog? _trace;
    private static MqttLiteClient? _client;
    private static string _defaultDevice = "";
    private static bool _verbose;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var cli = CliArgs.Parse(args, "--help", "--verbose", "--no-color");

        if (cli.Has("--help"))
        {
            Console.WriteLine("""
                EbikeMonitor.Probe —— 控制台版上位机（联调/验收工具）

                用法:
                  dotnet run --project src/EbikeMonitor.Probe
                  dotnet run --project src/EbikeMonitor.Probe -- --broker 192.168.1.10:1883 --verbose

                参数:
                  --broker <host:port>  默认 127.0.0.1:1883
                  --client <id>         MQTT 客户端 ID，默认 app-console
                                        （固定它才能收到离线期间的 QoS1 告警）
                  --trace <文件>        轨迹落盘路径，默认 data/trace-yyyyMMdd.jsonl
                  --device <设备号>     下发命令的默认设备
                  --verbose             打印每条位置报文

                交互命令（回车执行）:
                  list                设备列表
                  arm <id>            远程设防
                  disarm <id>         远程撤防
                  locate <id>         立即定位
                  trace <id>          轨迹统计
                  help                帮助
                  quit                退出
                """);
            return 0;
        }

        var (host, port) = CliArgs.SplitHostPort(cli.Str("--broker", "127.0.0.1:1883"));
        var clientId = cli.Str("--client", "app-console");
        var tracePath = cli.Str("--trace", Path.Combine("data", $"trace-{DateTime.Now:yyyyMMdd}.jsonl"));
        _defaultDevice = cli.Str("--device", "");
        _verbose = cli.Has("--verbose");
        var headless = cli.Int("--headless", 0);

        _trace = new JsonlTraceLog(tracePath);

        _client = new MqttLiteClient(new MqttClientOptions
        {
            Host = host,
            Port = port,
            ClientId = clientId,
            CleanSession = false,      // 关键：离线期间的 QoS1 告警由 Broker 缓存，重连补发
            KeepAliveSec = 30
        }, Ui.Debug);

        _client.MessageReceived += OnMessage;
        _client.ConnectionChanged += OnConnectionChanged;

        Registry.DeviceUpdated += OnDeviceUpdated;
        Registry.AlarmRaised += OnAlarmRaised;
        Registry.PositionReported += OnPosition;

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        Ui.Info($"连接 Broker {host}:{port} …");
        _client.Start();

        if (!await WaitConnectedAsync(_client, TimeSpan.FromSeconds(10)))
        {
            Ui.Error($"连不上 Broker {host}:{port}");
            Ui.Info("先运行: dotnet run --project src/EbikeMonitor.TestBroker");
            return 2;
        }

        await _client.SubscribeAsync(MqttTopics.AllUp, 1);

        Ui.Info($"订阅 {MqttTopics.AllUp}（QoS1，cleanSession=false）");
        Ui.Info($"轨迹落盘 → {Path.GetFullPath(tracePath)}");
        Ui.Info("输入 help 查看命令，quit 退出。");
        Console.WriteLine();

        var offlineSweeper = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(5), cts.Token); }
                catch (OperationCanceledException) { break; }

                if (Registry.SweepOffline(TimeSpan.FromSeconds(30), DateTimeOffset.Now) > 0)
                    Ui.Info("有设备心跳超时，已标记离线");
            }
        });

        if (headless > 0)
        {
            // 无人值守模式：跑 N 秒自动退出，用于脚本化验收（也方便我在 CI 里跑一遍）
            Ui.Info($"无人值守模式，{headless} 秒后自动退出");
            try { await Task.Delay(TimeSpan.FromSeconds(headless), cts.Token); }
            catch (OperationCanceledException) { /* ignore */ }
            cts.Cancel();
        }
        else
        {
            while (!cts.IsCancellationRequested)
            {
                var line = Console.ReadLine();
                if (line is null) break;

                line = line.Trim();
                if (line.Length == 0) continue;

                if (!await HandleCommandAsync(line)) break;
            }
            cts.Cancel();
        }

        await Task.Delay(300);            // 等落盘队列写完
        await _client.StopAsync();
        try { await offlineSweeper.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }

        await _trace.DisposeAsync();
        PrintSummary();
        return 0;
    }

    // ── 事件处理 ────────────────────────────────────────────────────────────

    private static void OnMessage(MqttReceivedMessage message)
    {
        if (!UplinkParser.TryParse(message.Topic, message.Text, DateTimeOffset.Now,
                                   out var inbound, out var error) || inbound is null)
        {
            Ui.Error($"报文解析失败: {error}  ← {message.Topic}");
            return;
        }

        if (_verbose && inbound.Kind == MqttTopics.Loc)
            Ui.Line($"  位置 {inbound.DeviceId} {DescribeLocation(inbound)}");

        Registry.Handle(inbound);
    }

    private static void OnDeviceUpdated(DeviceView device, InboundMessage message)
    {
        switch (message.Kind)
        {
            case MqttTopics.Hb:
                Ui.Line($"  心跳 {device.Id}  电量 {device.Battery}%  状态 {DeviceStatus.ToChinese(device.Status)}  " +
                        $"信号 {device.Csq}dBm");
                break;

            case MqttTopics.State:
                Ui.Line($"  状态 {device.Id}  {(device.Armed ? "设防" : "撤防")}  " +
                        $"{DeviceStatus.ToChinese(device.Status)}  电量 {device.Battery}%");
                break;
        }
    }

    private static void OnAlarmRaised(AlarmRecord alarm)
    {
        var (glat, glon) = CoordTransform.Wgs84ToGcj02(alarm.Lat, alarm.Lon);
        var mapLink = $"https://uri.amap.com/marker?position={glon:F6},{glat:F6}&name={alarm.DeviceId}";

        lock (ConsoleLock)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine();
            Console.WriteLine($"▲▲ 告警 [{AlarmTypes.ToChinese(alarm.Type)}] {alarm.DeviceId}  " +
                              $"{alarm.RecvAt:HH:mm:ss}");
            Console.ResetColor();
            Console.WriteLine($"   位置 {alarm.Lat:F6},{alarm.Lon:F6}  精度 ±{alarm.Acc:F1}m  " +
                              $"来源 {(alarm.Src == PosSource.Dr ? "IMU推算" : "GNSS")}  置信 {alarm.Conf:P0}");
            Console.WriteLine($"   特征 {alarm.Feat ?? "-"}");
            Console.WriteLine($"   地图 {mapLink}");
            Console.WriteLine();
        }
    }

    private static void OnPosition(TracePoint point)
    {
        if (_trace is null) return;
        _ = _trace.AppendAsync(point);       // 落盘不阻塞接收线程
    }

    private static void OnConnectionChanged(bool connected, string? reason)
    {
        if (connected) Ui.Info("MQTT 已连接");
        else Ui.Error($"MQTT 断开: {reason}（自动重连中…）");
    }

    // ── 命令 ────────────────────────────────────────────────────────────────

    private static async Task<bool> HandleCommandAsync(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var command = parts[0].ToLowerInvariant();
        var argument = parts.Length > 1 ? parts[1] : _defaultDevice;

        switch (command)
        {
            case "quit":
            case "exit":
                return false;

            case "help":
                Console.WriteLine("""
                  list                设备列表
                  arm <id>            远程设防
                  disarm <id>         远程撤防
                  locate <id>         立即定位
                  trace <id>          轨迹统计
                  quit                退出
                """);
                return true;

            case "list":
                PrintDeviceTable();
                return true;

            case "trace":
                PrintTraceStats(argument);
                return true;

            case "arm":
            case "disarm":
            case "locate":
                if (string.IsNullOrWhiteSpace(argument))
                {
                    Ui.Error("请指定设备号，例如: arm EB001");
                    return true;
                }
                await SendCommandAsync(argument, CommandToCode(command));
                return true;

            default:
                Ui.Error($"未知命令: {command}，输入 help 查看");
                return true;
        }
    }

    private static string CommandToCode(string command) => command switch
    {
        "arm" => Commands.Arm,
        "disarm" => Commands.Disarm,
        "locate" => Commands.Locate,
        _ => Commands.Locate
    };

    private static async Task SendCommandAsync(string deviceId, string command)
    {
        if (_client is null) return;

        var message = new CommandMsg
        {
            CmdId = Guid.NewGuid().ToString("N")[..12],
            Cmd = command,
            Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };

        var topic = MqttTopics.For(deviceId, MqttTopics.Cmd);
        var ok = await _client.PublishAsync(topic, MonitorJson.ToUtf8(message), qos: 1);

        if (ok) Ui.Info($"→ {Commands.ToChinese(command)} 已下发 {deviceId}（cmdId={message.CmdId}），等待设备 ack");
        else Ui.Error($"→ 下发失败，MQTT 未连接");
    }

    // ── 显示 ────────────────────────────────────────────────────────────────

    private static void PrintDeviceTable()
    {
        var devices = Registry.Snapshot();
        if (devices.Count == 0)
        {
            Ui.Info("还没有收到任何设备数据。启动模拟器试试:");
            Ui.Info("  dotnet run --project src/EbikeMonitor.Simulator -- --scenario push");
            return;
        }

        lock (ConsoleLock)
        {
            Console.WriteLine();
            Console.WriteLine("┌────────┬────────┬────────┬────────┬──────────┬──────────────────────┬────────┐");
            Console.WriteLine("│ 设备   │ 在线   │ 状态   │ 电量   │ 报警次数 │ 最后位置             │ 精度   │");
            Console.WriteLine("├────────┼────────┼────────┼────────┼──────────┼──────────────────────┼────────┤");
            foreach (var d in devices)
            {
                var online = d.Online ? "是" : "否";
                var status = DeviceStatus.ToChinese(d.Status);
                var pos = d.HasPosition ? $"{d.Lat:F5},{d.Lon:F5}" : "—";
                Console.WriteLine($"│ {d.Id,-6} │ {online,-6} │ {status,-6} │ {(d.Battery < 0 ? "—" : d.Battery + "%"),-6} │ " +
                                  $"{d.AlarmCount,8} │ {pos,-20} │ {(d.HasPosition ? "±" + d.Acc.ToString("F1") + "m" : "—"),-6} │");
            }
            Console.WriteLine("└────────┴────────┴────────┴────────┴──────────┴──────────────────────┴────────┘");
            Console.WriteLine($"  统计：接受 {Registry.AcceptedCount} 条，去重丢弃 {Registry.DuplicateDropped} 条");
            Console.WriteLine();
        }
    }

    private static void PrintTraceStats(string deviceId)
    {
        var path = _trace?.Path_ ?? "";
        if (!File.Exists(path))
        {
            Ui.Info("还没有轨迹文件");
            return;
        }

        var points = JsonlTraceLog.Read(path);
        if (!string.IsNullOrWhiteSpace(deviceId))
            points = points.Where(p => p.Id == deviceId).ToList();

        if (points.Count == 0)
        {
            Ui.Info("轨迹为空");
            return;
        }

        var simplified = GeoMath.Simplify(points, 1.0);
        var length = GeoMath.TrackLengthMeters(points);
        var start = points[0];
        var end = points[^1];

        Console.WriteLine();
        Console.WriteLine($"  轨迹 {path}");
        Console.WriteLine($"  点数 {points.Count}（抽稀后 {simplified.Count}）  总里程 {length:F1} m");
        Console.WriteLine($"  起点 {start.Lat:F6},{start.Lon:F6}  {start.When:MM-dd HH:mm:ss}");
        Console.WriteLine($"  终点 {end.Lat:F6},{end.Lon:F6}  {end.When:MM-dd HH:mm:ss}");
        Console.WriteLine($"  直线距离 {GeoMath.DistanceMeters(start.Lat, start.Lon, end.Lat, end.Lon):F1} m");
        Console.WriteLine();
    }

    private static void PrintSummary()
    {
        Console.WriteLine();
        Console.WriteLine($"本次会话：接受 {Registry.AcceptedCount} 条报文，去重丢弃 {Registry.DuplicateDropped} 条。");
    }

    private static string DescribeLocation(InboundMessage inbound)
    {
        var msg = inbound.As<LocationMsg>();
        return $"{msg.Lat:F6},{msg.Lon:F6} v={msg.Spd:F2}m/s acc=±{msg.Acc:F1}m src={msg.Src}";
    }

    private static async Task<bool> WaitConnectedAsync(MqttLiteClient client, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (client.IsConnected) return true;
            await Task.Delay(100);
        }
        return client.IsConnected;
    }
}

internal static class Ui
{
    private static readonly object Gate = new();

    public static void Line(string text)
    {
        lock (Gate)
        {
            Console.ForegroundColor = ConsoleColor.Gray;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {text}");
            Console.ResetColor();
        }
    }

    public static void Info(string text)
    {
        lock (Gate)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {text}");
            Console.ResetColor();
        }
    }

    public static void Error(string text)
    {
        lock (Gate)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {text}");
            Console.ResetColor();
        }
    }

    public static void Debug(string text)
    {
        lock (Gate)
        {
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {text}");
            Console.ResetColor();
        }
    }
}
