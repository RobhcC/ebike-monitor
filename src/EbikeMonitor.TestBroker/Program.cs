using System.Text;
using EbikeMonitor.Core.Cli;
using EbikeMonitor.Core.Mqtt;

Console.OutputEncoding = Encoding.UTF8;

var cli = CliArgs.Parse(args, "--help", "--quiet");

if (cli.Has("--help"))
{
    Console.WriteLine("""
        EbikeMonitor.TestBroker —— 本地 MQTT Broker（离线开发/答辩兜底用）

        用法:
          dotnet run --project src/EbikeMonitor.TestBroker
          dotnet run --project src/EbikeMonitor.TestBroker -- --port 1884 --bind 127.0.0.1

        参数:
          --port <n>      监听端口，默认 1883
          --bind <ip>     监听地址，默认 0.0.0.0（手机需要用电脑局域网 IP 连接）
          --auth          启用用户名密码校验（默认放行）
          --user u:p      添加账号，可重复
          --quiet         不打印连接日志

        提示: 首次运行 Windows 会弹防火墙授权，允许"专用网络"后手机才能连上。
        """);
    return 0;
}

var port = cli.Int("--port", 1883);
var bind = cli.Str("--bind", "0.0.0.0");
var quiet = cli.Has("--quiet");

var options = new MqttBrokerOptions
{
    BindAddress = bind,
    Port = port,
    RequireAuth = cli.Has("--auth"),
    Log = quiet ? null : Console.WriteLine
};

if (cli.Has("--auth"))
    options.Users["ebike-app"] = "change-me";

var broker = new MqttLiteBroker(options);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

await broker.StartAsync();

Console.WriteLine($"本地 Broker 运行中 → mqtt://127.0.0.1:{broker.Port}");
Console.WriteLine("（手机/模拟器请用电脑的局域网 IP，例如 mqtt://192.168.1.10:" + broker.Port + "）");
Console.WriteLine("按 Ctrl+C 停止。");
Console.WriteLine();

// 每 10 秒打印一次会话概况，联调时能一眼看出"谁在线、有没有积压"
var reporter = Task.Run(async () =>
{
    while (!cts.IsCancellationRequested)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(10), cts.Token); }
        catch (OperationCanceledException) { break; }

        var sessions = broker.SessionSummary();
        if (sessions.Count == 0) continue;

        Console.WriteLine($"[状态] 在线 {broker.OnlineClientCount} / 会话 {sessions.Count}");
        foreach (var line in sessions) Console.WriteLine("       " + line);
    }
});

try { await Task.Delay(Timeout.Infinite, cts.Token); }
catch (OperationCanceledException) { /* 正常退出 */ }

await broker.StopAsync();
try { await reporter.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }

Console.WriteLine("Broker 已停止。");
return 0;
