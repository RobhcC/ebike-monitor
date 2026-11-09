using System.Text;
using EbikeMonitor.Core.Cli;
using EbikeMonitor.Core.Mqtt;
using EbikeMonitor.Core.Models;
using EbikeMonitor.Simulator;

Console.OutputEncoding = Encoding.UTF8;

var cli = CliArgs.Parse(args, "--help", "--quiet", "--loop", "--list");

if (cli.Has("--help") || cli.Has("--list"))
{
    Console.WriteLine("""
        EbikeMonitor.Simulator —— 终端模拟器（用软件假装你的 STM32 在车上）

        作用：在没有硬件的情况下，把"终端 → Broker → 上位机"整条链路跑通。
              它发出的报文和真实固件完全一致，所以上位机不用改一行代码。

        用法:
          dotnet run --project src/EbikeMonitor.Simulator -- --scenario push
          dotnet run --project src/EbikeMonitor.Simulator -- --scenario blind --speed 4
          dotnet run --project src/EbikeMonitor.Simulator -- --id EB002 --broker 192.168.1.10:1883

        参数:
          --id <设备号>       默认 EB001
          --scenario <场景>   默认 push，可选见下表
          --speed <倍速>      时间压缩倍数，默认 1（联动调试建议 3~5）
          --broker <host:port> 默认 127.0.0.1:1883
          --loop              场景跑完自动重来
          --quiet             只看告警，不打印过程

        预置场景:
        """);

    foreach (var name in ScenarioLibrary.Names)
    {
        var s = ScenarioLibrary.Get(name);
        if (s is not null) Console.WriteLine($"  {name,-8} {s.Description}");
    }

    Console.WriteLine();
    Console.WriteLine("提示：先启动 TestBroker，再启动 Simulator，最后启动 Probe 看效果。");
    return 0;
}

var id = cli.Str("--id", "EB001");
var scenarioName = cli.Str("--scenario", "push");
var speedFactor = Math.Clamp(cli.Dbl("--speed", 1.0), 0.1, 60);
var quiet = cli.Has("--quiet");
var loop = cli.Has("--loop");
var (host, port) = CliArgs.SplitHostPort(cli.Str("--broker", "127.0.0.1:1883"));

var scenario = ScenarioLibrary.Get(scenarioName);
if (scenario is null)
{
    Console.WriteLine($"未知场景：{scenarioName}。可选：{string.Join(", ", ScenarioLibrary.Names)}");
    return 1;
}

void Log(string message)
{
    if (!quiet) Console.WriteLine($"[sim] {message}");
}

var client = new MqttLiteClient(new MqttClientOptions
{
    Host = host,
    Port = port,
    ClientId = $"term-{id}",
    CleanSession = true,
    KeepAliveSec = 30
}, Log);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

client.Start();

if (!await WaitConnectedAsync(client, TimeSpan.FromSeconds(10), cts.Token))
{
    Console.WriteLine($"× 连不上 Broker {host}:{port}");
    Console.WriteLine("  1) 先打开另一个终端运行: dotnet run --project src/EbikeMonitor.TestBroker");
    Console.WriteLine("  2) 或确认 --broker 指向了你的 EMQX 地址");
    await client.DisposeAsync();
    return 2;
}

Console.WriteLine($"模拟终端 {id} 已上线 → {host}:{port}");

try
{
    do
    {
        var device = new SimDevice(id);
        await RunScenarioAsync(device, scenario, speedFactor, client, Log, cts.Token);

        if (!cts.IsCancellationRequested)
        {
            await PublishAsync(client, new StateMsg
            {
                Id = id, Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Seq = 9999,
                Stat = DeviceStatus.Armed, Arm = true, Bat = 85, Fence = true, Ver = "sim-0.1"
            }, retain: true, Log);

            Console.WriteLine("场景结束。");
        }

        if (loop && !cts.IsCancellationRequested)
        {
            Console.WriteLine("2 秒后重播…");
            await Task.Delay(2000, cts.Token);
        }
    } while (loop && !cts.IsCancellationRequested);
}
catch (OperationCanceledException) { /* Ctrl+C */ }

await client.DisposeAsync();
Console.WriteLine("模拟终端已下线。");
return 0;

// ─────────────────────────────────────────────────────────────────────────────

static async Task RunScenarioAsync(SimDevice sim, Scenario scenario, double speed,
                                   MqttLiteClient client, Action<string> log, CancellationToken ct)
{
    Console.WriteLine();
    Console.WriteLine($"── 场景 {scenario.Name}：{scenario.Description}");
    Console.WriteLine($"   {scenario.DurationSec:F0} s 虚拟时间 · {speed:F1}× 速 · 设备 {sim.Id}");
    Console.WriteLine();

    await PublishAsync(client, sim.State(), retain: true, log);

    var fired = new HashSet<int>();
    const double tick = 0.5;
    double locAcc = 0;
    double hbAcc = 0;

    for (var t = 0.0; t <= scenario.DurationSec; t += tick)
    {
        if (ct.IsCancellationRequested) return;

        for (var i = 0; i < scenario.Events.Count; i++)
        {
            if (fired.Contains(i) || scenario.Events[i].At > t) continue;
            fired.Add(i);
            Console.WriteLine($"  t={t,5:F1}s  · {scenario.Events[i].Description}");
            scenario.Events[i].Apply(sim);
        }

        sim.Advance(tick);

        if (sim.TakeAlarm() is { } alarm)
        {
            var ok = await PublishAsync(client, alarm, false, log);
            Console.WriteLine($"  t={t,5:F1}s  ▲ 告警 {AlarmTypes.ToChinese(alarm.Type),-6} ({alarm.Type})  " +
                              $"{(ok ? "已上报" : "上报失败")}  特征: {alarm.Feat}");
        }

        locAcc += tick;
        if (locAcc >= 2)
        {
            locAcc = 0;
            await PublishAsync(client, sim.Location(), false, log);
        }

        hbAcc += tick;
        if (hbAcc >= 10)
        {
            hbAcc = 0;
            await PublishAsync(client, sim.Heartbeat(), false, log);
            await PublishAsync(client, sim.State(), retain: true, log);
        }

        try { await Task.Delay(TimeSpan.FromMilliseconds(tick * 1000 / speed), ct); }
        catch (OperationCanceledException) { return; }
    }
}

static async Task<bool> PublishAsync<T>(MqttLiteClient client, T message, bool retain,
                                        Action<string> log) where T : notnull
{
    var kind = message switch
    {
        HeartbeatMsg => MqttTopics.Hb,
        LocationMsg => MqttTopics.Loc,
        AlarmMsg => MqttTopics.Alarm,
        StateMsg => MqttTopics.State,
        _ => null
    };

    if (kind is null || message is not UpMessage up)
    {
        log($"未知报文类型 {typeof(T).Name}");
        return false;
    }

    var topic = MqttTopics.For(up.Id, kind);
    var qos = message is AlarmMsg or StateMsg ? (byte)1 : (byte)0;

    var ok = await client.PublishAsync(topic, MonitorJson.ToUtf8(message), qos, retain);
    if (!ok) log($"发布失败 {topic}");
    return ok;
}

static async Task<bool> WaitConnectedAsync(MqttLiteClient client, TimeSpan timeout, CancellationToken ct)
{
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
        if (client.IsConnected) return true;
        try { await Task.Delay(100, ct); }
        catch (OperationCanceledException) { return false; }
    }
    return client.IsConnected;
}
