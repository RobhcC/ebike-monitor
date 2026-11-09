using System.Collections.Concurrent;
using System.Diagnostics;
using EbikeMonitor.Core.App;
using EbikeMonitor.Core.Models;
using EbikeMonitor.Core.Mqtt;

namespace EbikeMonitor.App.Services;

/// <summary>连接结果。界面必须能区分"成功"和"失败了以及为什么"，不能只有一句话。</summary>
public sealed record ConnectResult(bool Success, string Message);

/// <summary>
/// App 的大脑：持有唯一一条 MQTT 连接和唯一一份设备表。
/// 页面只订阅它的事件，不直接碰网络，这样"连接断了界面还在"、
/// "切到后台再回来状态还在"都不用额外写代码。
/// </summary>
public sealed class MonitorHub : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, List<TracePoint>> _tracks = new();
    private readonly List<AlarmRecord> _alarms = new();

    private MqttLiteClient? _client;
    private CancellationTokenSource? _sweeper;

    public MonitorHub()
    {
        // 注意：配置读取放在构造函数里、并且自身不抛异常。
        // 绝不要写成字段初始化器 —— 那样一旦读配置失败，App 连窗口都显示不出来。
        Host = AppSettings.Get("broker.host", "127.0.0.1");
        Port = AppSettings.GetInt("broker.port", 1883);

        Registry.DeviceUpdated += (_, _) => DevicesChanged?.Invoke();
        Registry.AlarmRaised += OnAlarmRaised;
        Registry.PositionReported += OnPositionReported;
    }

    public DeviceRegistry Registry { get; } = new();

    /// <summary>当前正在看的车。设备页点哪台，车辆页/地图页就跟着换。</summary>
    public string? SelectedDeviceId { get; set; }

    public DeviceView? SelectedDevice
        => SelectedDeviceId is { Length: > 0 } id ? Registry.Get(id) : null;

    public bool IsConnected => _client?.IsConnected ?? false;

    public string Host { get; private set; }
    public int Port { get; private set; }

    public event Action? DevicesChanged;
    public event Action<AlarmRecord>? AlarmArrived;
    public event Action<bool, string>? ConnectionChanged;
    public event Action<TracePoint>? PositionArrived;

    public IReadOnlyList<AlarmRecord> Alarms
    {
        get { lock (_alarms) return _alarms.ToList(); }
    }

    public IReadOnlyList<TracePoint> TrackOf(string deviceId)
        => _tracks.TryGetValue(deviceId, out var list)
            ? list.ToArray()
            : Array.Empty<TracePoint>();

    // ── 连接 ────────────────────────────────────────────────────────────────

    public async Task<ConnectResult> ConnectAsync(string host, int port)
    {
        await _gate.WaitAsync();
        try
        {
            await DisposeClientAsync();

            Host = host;
            Port = port;
            AppSettings.Set("broker.host", host);
            AppSettings.SetInt("broker.port", port);

            var client = new MqttLiteClient(new MqttClientOptions
            {
                Host = host,
                Port = port,
                // 固定 clientId + 不清会话：App 被杀掉期间，Broker 会替你攒着 QoS1 告警
                ClientId = "ebike-app",
                CleanSession = false,
                KeepAliveSec = 30
            }, msg => Debug.WriteLine(msg));

            client.MessageReceived += OnMessage;
            client.ConnectionChanged += OnConnectionChanged;

            _client = client;
            client.Start();
            await client.SubscribeAsync(MqttTopics.AllUp, 1);

            StartSweeper();

            // 必须等一个明确的结果：首次连接失败时不会有任何事件，界面会永远卡在"连接中…"
            var connected = await client.WaitFirstConnectionAsync(TimeSpan.FromSeconds(8));

            return connected
                ? new ConnectResult(true, $"已连接 {host}:{port}")
                : new ConnectResult(false,
                    $"8 秒内连不上 {host}:{port}。请确认 TestBroker 已启动，或地址端口填错。");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        await _gate.WaitAsync();
        try { await DisposeClientAsync(); }
        finally { _gate.Release(); }
    }

    /// <summary>App 回到前台时调用：没有连接就按上次的地址重连。</summary>
    public async Task EnsureStartedAsync()
    {
        if (_client is null) await ConnectAsync(Host, Port);
    }

    private async Task DisposeClientAsync()
    {
        _sweeper?.Cancel();
        _sweeper = null;

        var client = _client;
        _client = null;

        if (client is null) return;

        client.MessageReceived -= OnMessage;
        client.ConnectionChanged -= OnConnectionChanged;
        await client.DisposeAsync();
    }

    private void StartSweeper()
    {
        _sweeper = new CancellationTokenSource();
        var token = _sweeper.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(10), token); }
                catch (OperationCanceledException) { break; }

                // 心跳超时 3 倍判离线（4G 模块的 AT MQTT 不一定支持遗嘱消息）
                if (Registry.SweepOffline(TimeSpan.FromSeconds(30), DateTimeOffset.Now) > 0)
                    DevicesChanged?.Invoke();
            }
        }, token);
    }

    // ── 报文处理 ────────────────────────────────────────────────────────────

    private void OnMessage(MqttReceivedMessage message)
    {
        if (!UplinkParser.TryParse(message.Topic, message.Text, DateTimeOffset.Now,
                                   out var inbound, out var error) || inbound is null)
        {
            Debug.WriteLine($"[hub] 报文解析失败 {error}");
            return;
        }

        Registry.Handle(inbound);
    }

    private void OnConnectionChanged(bool connected, string? reason)
    {
        ConnectionChanged?.Invoke(connected, reason ?? "");
    }

    private void OnAlarmRaised(AlarmRecord alarm)
    {
        lock (_alarms)
        {
            _alarms.Insert(0, alarm);
            if (_alarms.Count > 500) _alarms.RemoveAt(_alarms.Count - 1);
        }

        AlarmArrived?.Invoke(alarm);
    }

    private void OnPositionReported(TracePoint point)
    {
        var list = _tracks.GetOrAdd(point.Id, _ => new List<TracePoint>());

        lock (list)
        {
            list.Add(point);
            if (list.Count > 20000) list.RemoveRange(0, 2000);
        }

        PositionArrived?.Invoke(point);
    }

    // ── 下行命令 ────────────────────────────────────────────────────────────

    public async Task<bool> SendCommandAsync(string deviceId, string command)
    {
        var client = _client;
        if (client is null || !client.IsConnected) return false;

        var message = new CommandMsg
        {
            CmdId = Guid.NewGuid().ToString("N")[..12],
            Cmd = command,
            Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };

        return await client.PublishAsync(
            MqttTopics.For(deviceId, MqttTopics.Cmd),
            MonitorJson.ToUtf8(message),
            qos: 1);
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeClientAsync();
        _gate.Dispose();
    }
}
