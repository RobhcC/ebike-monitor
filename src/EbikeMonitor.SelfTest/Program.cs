using System.Diagnostics;
using System.Text;
using EbikeMonitor.Core.App;
using EbikeMonitor.Core.Geo;
using EbikeMonitor.Core.Models;
using EbikeMonitor.Core.Mqtt;

namespace EbikeMonitor.SelfTest;

/// <summary>
/// 零依赖自检程序。一条命令验证全部关键行为：
///   dotnet run --project src/EbikeMonitor.SelfTest
///
/// 为什么不用 xunit：本项目要能在任何一台装了 .NET SDK 的电脑上直接跑，
/// 不依赖测试宿主、不需要还原额外的包。毕业论文的"测试"章节可以直接拿这份输出当证据。
/// </summary>
internal static class Program
{
    private static int _passed;
    private static int _failed;

    private const double Lat = 31.230418;
    private const double Lon = 121.473701;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        Console.WriteLine("════════════════════════════════════════════════════");
        Console.WriteLine(" EbikeMonitor 核心自检");
        Console.WriteLine("════════════════════════════════════════════════════");
        Console.WriteLine();

        Section("几何计算");
        Check("正北 1 km 距离 ≈ 1000 m", () =>
        {
            var (lat2, lon2) = GeoMath.FromEnu(Lat, Lon, 0, 1000);
            var d = GeoMath.DistanceMeters(Lat, Lon, lat2, lon2);
            return d is > 995 and < 1005;
        });

        Check("ENU 正反算往返误差 < 1 m", () =>
        {
            var (lat2, lon2) = GeoMath.FromEnu(Lat, Lon, 120, -80);
            var (east, north) = GeoMath.ToEnu(Lat, Lon, lat2, lon2);
            return Math.Abs(east - 120) < 1 && Math.Abs(north + 80) < 1;
        });

        Check("围栏越界量计算正确", () =>
        {
            var fence = new Fence { Lat = Lat, Lon = Lon, RadiusM = 50 };
            var (lat2, lon2) = GeoMath.FromEnu(Lat, Lon, 0, 54);
            var inside = GeoMath.InsideFence(lat2, lon2, fence, out var overshoot);
            return !inside && overshoot is > 2.5 and < 5.5;
        });

        Check("轨迹抽稀保留首尾点", () =>
        {
            var points = new List<TracePoint>
            {
                new() { Lat = Lat, Lon = Lon },
                new() { Lat = Lat + 0.00001, Lon = Lon + 0.00001 },
                new() { Lat = Lat + 0.001, Lon = Lon }
            };
            var simplified = GeoMath.Simplify(points, 5.0);
            return simplified.Count == 2
                   && simplified[0].Lat == points[0].Lat
                   && simplified[^1].Lat == points[^1].Lat;
        });

        Section("坐标系转换");
        Check("WGS84→GCJ02→WGS84 往返 < 0.5 m", () =>
        {
            const double lat = 39.908692, lon = 116.397477;
            var (gLat, gLon) = CoordTransform.Wgs84ToGcj02(lat, lon);
            var (wLat, wLon) = CoordTransform.Gcj02ToWgs84(gLat, gLon);
            return GeoMath.DistanceMeters(lat, lon, wLat, wLon) < 0.5;
        });

        Check("上海附近 GCJ02 偏移量在 100~800 m 量级", () =>
        {
            var (gLat, gLon) = CoordTransform.Wgs84ToGcj02(Lat, Lon);
            var offset = GeoMath.DistanceMeters(Lat, Lon, gLat, gLon);
            return offset is > 100 and < 800;
        });

        Check("境外坐标不做偏移", () =>
        {
            var (lat, lon) = CoordTransform.Wgs84ToGcj02(48.8566, 2.3522);
            return Math.Abs(lat - 48.8566) < 1e-9 && Math.Abs(lon - 2.3522) < 1e-9;
        });

        Section("主题与协议");
        Check("主题解析 ebike/{id}/{kind}", () =>
            MqttTopics.TryParse("ebike/EB001/alarm", out var id, out var kind)
            && id == "EB001" && kind == "alarm");

        Check("非法主题被拒绝", () =>
            !MqttTopics.TryParse("ebike/EB001", out _, out _)
            && !MqttTopics.TryParse("other/EB001/alarm", out _, out _)
            && !MqttTopics.TryParse("ebike//alarm", out _, out _));

        Check("通配符 + 与 # 匹配正确", () =>
            MqttTopics.Matches("ebike/+/alarm", "ebike/EB001/alarm")
            && MqttTopics.Matches("ebike/#", "ebike/EB001/loc")
            && !MqttTopics.Matches("ebike/+/alarm", "ebike/EB001/loc")
            && !MqttTopics.Matches("ebike/EB001/+", "ebike/EB002/loc"));

        Check("告警报文序列化/反序列化无损", () =>
        {
            var alarm = new AlarmMsg
            {
                Id = "EB001", Ts = 1762000000, Seq = 1024, Type = AlarmTypes.Move,
                Lat = 31.2304, Lon = 121.4737, Acc = 3.2, Spd = 0.7, Bat = 86,
                Feat = "Δ|a|=52mg"
            };

            var json = MonitorJson.Serialize(alarm);
            if (!json.Contains("\"type\":\"MOVE\"")) return false;

            if (!UplinkParser.TryParse("ebike/EB001/alarm", json, DateTimeOffset.Now,
                                       out var inbound, out _)) return false;

            var parsed = inbound!.As<AlarmMsg>();
            return parsed.Seq == 1024
                   && Math.Abs(parsed.Lat - 31.2304) < 1e-6
                   && parsed.Feat == "Δ|a|=52mg";
        });

        Check("报文 id 与主题 id 不一致时拒绝", () =>
        {
            var json = MonitorJson.Serialize(new AlarmMsg { Id = "EB999", Ts = 1, Seq = 1 });
            return !UplinkParser.TryParse("ebike/EB001/alarm", json, DateTimeOffset.Now, out _, out var error)
                   && error!.Contains("不一致");
        });

        Section("去重与状态机");
        Check("序号闸门丢弃重复、放行乱序首包", () =>
        {
            var gate = new SeqGate();
            return gate.Accept("EB001", 10)
                   && !gate.Accept("EB001", 10)
                   && gate.Accept("EB001", 11)
                   && !gate.Accept("EB001", 11)
                   && gate.Accept("EB001", 9)
                   && !gate.Accept("EB001", 9);
        });

        Check("设备注册表更新视图并统计重复", () =>
        {
            var registry = new DeviceRegistry();
            var json = MonitorJson.Serialize(new AlarmMsg
            {
                Id = "EB001", Ts = 1762000000, Seq = 5, Type = AlarmTypes.Lift,
                Lat = Lat, Lon = Lon, Acc = 4, Bat = 80
            });

            UplinkParser.TryParse("ebike/EB001/alarm", json, DateTimeOffset.Now, out var inbound, out _);

            var first = registry.Handle(inbound!);
            var second = registry.Handle(inbound!);
            var device = registry.Get("EB001");

            return first && !second
                   && registry.DuplicateDropped == 1
                   && device is not null
                   && device.LastAlarmType == AlarmTypes.Lift
                   && device.AlarmCount == 1;
        });

        Check("心跳超时把设备标记为离线", () =>
        {
            var registry = new DeviceRegistry();
            var json = MonitorJson.Serialize(new HeartbeatMsg
            {
                Id = "EB001", Ts = 1, Seq = 1, Bat = 80, Stat = DeviceStatus.Armed
            });

            UplinkParser.TryParse("ebike/EB001/hb", json, DateTimeOffset.Now.AddMinutes(-10),
                                  out var inbound, out _);
            registry.Handle(inbound!);

            var changed = registry.SweepOffline(TimeSpan.FromSeconds(30), DateTimeOffset.Now);
            return changed == 1 && registry.Get("EB001")!.Online == false;
        });

        Section("MQTT 链路（本机 Broker）");

        await CheckAsync("发布/订阅 QoS1 端到端可达", async () =>
        {
            await using var broker = new MqttLiteBroker(new MqttBrokerOptions
            {
                BindAddress = "127.0.0.1", Port = 0
            });
            await broker.StartAsync();

            await using var sub = new MqttLiteClient(new MqttClientOptions
            {
                Host = "127.0.0.1", Port = broker.Port, ClientId = "selftest-sub", CleanSession = true
            });
            await using var pub = new MqttLiteClient(new MqttClientOptions
            {
                Host = "127.0.0.1", Port = broker.Port, ClientId = "selftest-pub", CleanSession = true
            });

            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            sub.MessageReceived += m => received.TrySetResult(m.Text);

            sub.Start();
            if (!await WaitConnectedAsync(sub)) return false;

            await sub.SubscribeAsync("ebike/+/alarm", 1);

            pub.Start();
            if (!await WaitConnectedAsync(pub)) return false;

            const string payload = "{\"id\":\"EB001\",\"type\":\"MOVE\",\"seq\":1}";
            var sent = await pub.PublishAsync("ebike/EB001/alarm",
                                              Encoding.UTF8.GetBytes(payload), qos: 1);

            if (!sent) return false;

            var done = await Task.WhenAny(received.Task, Task.Delay(5000));
            return done == received.Task && await received.Task == payload;
        });

        await CheckAsync("retained 状态：新订阅者立刻拿到", async () =>
        {
            await using var broker = new MqttLiteBroker(new MqttBrokerOptions
            {
                BindAddress = "127.0.0.1", Port = 0
            });
            await broker.StartAsync();

            await using var publisher = new MqttLiteClient(new MqttClientOptions
            {
                Host = "127.0.0.1", Port = broker.Port, ClientId = "st-pub2", CleanSession = true
            });
            publisher.Start();
            if (!await WaitConnectedAsync(publisher)) return false;

            const string state = "{\"id\":\"EB009\",\"stat\":\"ARMED\",\"arm\":true,\"seq\":7}";
            await publisher.PublishAsync("ebike/EB009/state", Encoding.UTF8.GetBytes(state),
                                         qos: 1, retain: true);

            // 后连上来的订阅者，不应该"等下一次心跳"才知道设备状态
            await using var subscriber = new MqttLiteClient(new MqttClientOptions
            {
                Host = "127.0.0.1", Port = broker.Port, ClientId = "st-sub2", CleanSession = true
            });

            var got = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            subscriber.MessageReceived += m => got.TrySetResult(m.Text);

            subscriber.Start();
            if (!await WaitConnectedAsync(subscriber)) return false;
            await subscriber.SubscribeAsync("ebike/+/state", 1);

            var done = await Task.WhenAny(got.Task, Task.Delay(5000));
            return done == got.Task && await got.Task == state;
        });

        await CheckAsync("离线期间 QoS1 告警在重连后补发", async () =>
        {
            await using var broker = new MqttLiteBroker(new MqttBrokerOptions
            {
                BindAddress = "127.0.0.1", Port = 0
            });
            await broker.StartAsync();

            const string clientId = "st-offline-app";

            // 第一次上线：建立会话与订阅，然后离线（模拟 App 被系统杀掉）
            await using (var first = new MqttLiteClient(new MqttClientOptions
            {
                Host = "127.0.0.1", Port = broker.Port, ClientId = clientId, CleanSession = false
            }))
            {
                first.Start();
                if (!await WaitConnectedAsync(first)) return false;
                await first.SubscribeAsync("ebike/+/alarm", 1);
                await first.StopAsync();
            }

            await Task.Delay(300);   // 等 Broker 处理完断连

            // App 离线期间，终端发出告警
            await using (var publisher = new MqttLiteClient(new MqttClientOptions
            {
                Host = "127.0.0.1", Port = broker.Port, ClientId = "st-term", CleanSession = true
            }))
            {
                publisher.Start();
                if (!await WaitConnectedAsync(publisher)) return false;

                await publisher.PublishAsync("ebike/EB001/alarm",
                    Encoding.UTF8.GetBytes("{\"id\":\"EB001\",\"type\":\"MOVE\",\"seq\":3}"),
                    qos: 1);
                await Task.Delay(300);
                await publisher.StopAsync();
            }

            // 重新上线：应当收到离线期间的告警
            await using var second = new MqttLiteClient(new MqttClientOptions
            {
                Host = "127.0.0.1", Port = broker.Port, ClientId = clientId, CleanSession = false
            });

            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            second.MessageReceived += m => received.TrySetResult(m.Text);

            second.Start();
            if (!await WaitConnectedAsync(second)) return false;

            var done = await Task.WhenAny(received.Task, Task.Delay(5000));
            return done == received.Task
                   && (await received.Task).Contains("\"type\":\"MOVE\"");
        });

        await CheckAsync("连不上时能在超时后明确返回 false（界面不会卡在\"连接中\"）", async () =>
        {
            // 127.0.0.1:1 上没有任何服务，连接会被立刻拒绝
            await using var client = new MqttLiteClient(new MqttClientOptions
            {
                Host = "127.0.0.1",
                Port = 1,
                ClientId = "selftest-nowhere",
                CleanSession = true
            });

            client.Start();

            var stopwatch = Stopwatch.StartNew();
            var connected = await client.WaitFirstConnectionAsync(TimeSpan.FromSeconds(2));
            stopwatch.Stop();

            // 必须：返回 false，且在超时附近返回（不能立刻返回、也不能永远等）
            return !connected
                   && stopwatch.Elapsed >= TimeSpan.FromSeconds(1.5)
                   && stopwatch.Elapsed < TimeSpan.FromSeconds(6);
        });

        Console.WriteLine();
        Console.WriteLine("════════════════════════════════════════════════════");
        Console.WriteLine($" 通过 {_passed} 项，失败 {_failed} 项");
        Console.WriteLine("════════════════════════════════════════════════════");

        return _failed == 0 ? 0 : 1;
    }

    // ── 迷你测试框架 ────────────────────────────────────────────────────────

    private static void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine($"▌ {title}");
    }

    private static void Check(string name, Func<bool> body)
    {
        try
        {
            if (body()) Pass(name);
            else Fail(name, "断言未通过");
        }
        catch (Exception ex)
        {
            Fail(name, ex.Message);
        }
    }

    private static async Task CheckAsync(string name, Func<Task<bool>> body)
    {
        try
        {
            if (await body()) Pass(name);
            else Fail(name, "断言未通过");
        }
        catch (Exception ex)
        {
            Fail(name, ex.Message);
        }
    }

    private static void Pass(string name)
    {
        _passed++;
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write("  ✓ ");
        Console.ResetColor();
        Console.WriteLine(name);
    }

    private static void Fail(string name, string reason)
    {
        _failed++;
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Write("  ✗ ");
        Console.ResetColor();
        Console.WriteLine($"{name}  ← {reason}");
    }

    private static async Task<bool> WaitConnectedAsync(MqttLiteClient client)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (client.IsConnected) return true;
            await Task.Delay(50);
        }
        return false;
    }
}
