using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.Core.Mqtt;

public sealed class MqttClientOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1883;

    /// <summary>必须稳定。用 Guid 会导致 cleanSession=false 的会话永远接不上。</summary>
    public string ClientId { get; set; } = "ebike-app";

    public string? Username { get; set; }
    public string? Password { get; set; }

    public ushort KeepAliveSec { get; set; } = 30;

    /// <summary>false = Broker 为你在离线期间保留 QoS1 消息（告警不丢的关键）。</summary>
    public bool CleanSession { get; set; } = false;

    public string? WillTopic { get; set; }
    public string? WillPayload { get; set; }
    public byte WillQos { get; set; }
    public bool WillRetain { get; set; }

    public bool UseTls { get; set; }
    public string? TlsHost { get; set; }

    /// <summary>仅调试用：接受自签名证书。生产必须 false。</summary>
    public bool AllowInvalidCert { get; set; }

    public int ConnectTimeoutMs { get; set; } = 8000;
    public int ReconnectMinSec { get; set; } = 1;
    public int ReconnectMaxSec { get; set; } = 30;
}

public sealed class MqttReceivedMessage
{
    public string Topic { get; init; } = "";
    public byte[] Payload { get; init; } = Array.Empty<byte>();
    public byte Qos { get; init; }
    public bool Retain { get; init; }

    public string Text => Encoding.UTF8.GetString(Payload);
}

/// <summary>
/// MQTT 3.1.1 客户端（教学用最小实现，零第三方依赖）。
///
/// 能力：CONNECT/CONNACK、SUBSCRIBE/SUBACK、PUBLISH(QoS0/1)/PUBACK、
///       PINGREQ/PINGRESP、DISCONNECT、cleanSession=false 断线续用、
///       指数退避自动重连、可选 TLS。
///
/// 与 MQTTnet 的对应关系（将来要换，只需换这一个类）：
///   Mqttnet  MqttClient.ConnectAsync      → 此处 StartAsync（内部自动重连）
///   Mqttnet  MqttClient.SubscribeAsync    → 此处 SubscribeAsync
///   Mqttnet  MqttClient.PublishAsync      → 此处 PublishAsync
///   Mqttnet  ApplicationMessageReceivedAsync → 此处 MessageReceived
/// </summary>
public sealed class MqttLiteClient : IAsyncDisposable
{
    private readonly MqttClientOptions _o;
    private readonly Action<string>? _log;

    private readonly ConcurrentDictionary<string, byte> _subscriptions = new();
    private readonly ConcurrentDictionary<ushort, TaskCompletionSource<bool>> _pendingPubAck = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();

    private TcpClient? _tcp;
    private Stream? _stream;
    private Task? _supervisor;
    private long _lastRxTicks;
    private int _packetId;
    private volatile bool _connected;
    private volatile bool _disposed;

    public MqttLiteClient(MqttClientOptions options, Action<string>? log = null)
    {
        _o = options;
        _log = log;
        if (string.IsNullOrWhiteSpace(_o.ClientId))
            throw new ArgumentException("ClientId 不能为空");
    }

    public event Action<MqttReceivedMessage>? MessageReceived;
    public event Action<bool, string?>? ConnectionChanged;

    public bool IsConnected => _connected;
    public MqttClientOptions Options => _o;

    /// <summary>启动连接与自动重连。方法立即返回，连接在后台进行。</summary>
    public void Start()
    {
        if (_supervisor is not null) return;
        _supervisor = Task.Run(() => SuperviseAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { /* ignore */ }
        if (_supervisor is not null)
        {
            try { await _supervisor.WaitAsync(TimeSpan.FromSeconds(3)); } catch { /* ignore */ }
        }
        CloseTransport();
    }

    // ── 订阅 ────────────────────────────────────────────────────────────────

    public async Task<bool> SubscribeAsync(string topicFilter, byte qos = 1)
    {
        if (string.IsNullOrWhiteSpace(topicFilter)) return false;
        _subscriptions[topicFilter] = qos;

        var stream = _stream;
        if (stream is null || !_connected) return false;   // 连上后会自动补订阅

        try
        {
            var packet = new MqttPacketBuilder()
                .U16(NextPacketId())
                .Str(topicFilter)
                .Byte(qos)
                .Build(MqttPacketType.Subscribe, 0x02);

            await SendAsync(stream, packet);
            return true;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[mqtt] 订阅失败 {topicFilter}: {ex.Message}");
            return false;
        }
    }

    // ── 发布 ────────────────────────────────────────────────────────────────

    /// <returns>true=已交给 TCP；离线返回 false（调用方决定是否缓存）。</returns>
    public async Task<bool> PublishAsync(string topic, byte[] payload,
                                        byte qos = 0, bool retain = false,
                                        CancellationToken ct = default)
    {
        var stream = _stream;
        if (stream is null || !_connected) return false;

        TaskCompletionSource<bool>? ack = null;
        ushort pid = 0;

        try
        {
            var flags = (byte)((qos << 1) | (retain ? 0x01 : 0x00));
            var builder = new MqttPacketBuilder().Str(topic);

            if (qos > 0)
            {
                pid = NextPacketId();
                builder.U16(pid);
                ack = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pendingPubAck[pid] = ack;
            }

            builder.Raw(payload);
            await SendAsync(stream, builder.Build(MqttPacketType.Publish, flags));

            if (ack is null) return true;

            var completed = await Task.WhenAny(ack.Task, Task.Delay(5000, ct));
            var ok = completed == ack.Task && ack.Task.Result;
            if (!ok) _log?.Invoke($"[mqtt] QoS1 未收到 PUBACK: {topic}");
            return ok;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[mqtt] 发布失败 {topic}: {ex.Message}");
            return false;
        }
        finally
        {
            if (pid != 0) _pendingPubAck.TryRemove(pid, out _);
        }
    }

    public Task<bool> PublishJsonAsync<T>(string topic, T value, byte qos = 0, bool retain = false)
        => PublishAsync(topic, MonitorJson.ToUtf8(value), qos, retain);

    // ── 连接管理 ────────────────────────────────────────────────────────────

    private async Task SuperviseAsync(CancellationToken ct)
    {
        var attempt = 0;

        while (!ct.IsCancellationRequested)
        {
            string? error = null;
            TcpClient? tcp = null;

            try
            {
                tcp = new TcpClient { NoDelay = true };
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(_o.ConnectTimeoutMs);
                    await tcp.ConnectAsync(_o.Host, _o.Port, timeout.Token);
                }

                Stream stream = tcp.GetStream();

                if (_o.UseTls)
                {
                    var ssl = new SslStream(stream, false,
                        (_, _, _, errors) => _o.AllowInvalidCert || errors == SslPolicyErrors.None);
                    await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = _o.TlsHost ?? _o.Host
                    }, ct);
                    stream = ssl;
                }

                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(_o.ConnectTimeoutMs);
                    await SendConnectAsync(stream, timeout.Token);

                    var connack = await MqttCodec.ReadPacketAsync(stream, timeout.Token)
                        ?? throw new IOException("等待 CONNACK 时连接被关闭");

                    if (connack.Type != MqttPacketType.ConnAck || connack.Body.Length < 2)
                        throw new IOException($"不是 CONNACK: {connack.Type}");

                    var returnCode = connack.Body[1];
                    if (returnCode != 0)
                        throw new IOException($"Broker 拒绝连接，返回码 {returnCode}（4=用户名密码错误, 5=未授权）");

                    var sessionPresent = (connack.Body[0] & 0x01) != 0;
                    _log?.Invoke($"[mqtt] 已连接 {_o.Host}:{_o.Port} " +
                                 $"(clientId={_o.ClientId}, 会话续用={sessionPresent})");
                }

                _tcp = tcp;
                _stream = stream;
                Interlocked.Exchange(ref _lastRxTicks, Environment.TickCount64);
                attempt = 0;

                await ResubscribeAllAsync(stream, ct);
                SetConnected(true, null);

                var keepAlive = KeepAliveLoopAsync(stream, ct);
                await ReceiveLoopAsync(stream, ct);
                error = "连接被对端关闭";
                await keepAlive;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                SetConnected(false, error);
                CloseTransport();
                TryRemoveTcp(ref tcp);
            }

            if (ct.IsCancellationRequested) break;

            attempt++;
            var delaySec = Math.Min(_o.ReconnectMaxSec,
                                    _o.ReconnectMinSec * Math.Pow(2, Math.Min(attempt, 5)));
            _log?.Invoke($"[mqtt] {delaySec:F0}s 后重连（第 {attempt} 次）：{error}");
            try { await Task.Delay(TimeSpan.FromSeconds(delaySec), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void TryRemoveTcp(ref TcpClient? tcp)
    {
        try { tcp?.Dispose(); } catch { /* ignore */ }
        tcp = null;
    }

    private async Task SendConnectAsync(Stream stream, CancellationToken ct)
    {
        byte flags = 0;
        if (!string.IsNullOrEmpty(_o.Username)) flags |= 0x80;
        if (!string.IsNullOrEmpty(_o.Password)) flags |= 0x40;
        if (_o.WillTopic is not null)
        {
            flags |= 0x04;
            flags |= (byte)((_o.WillQos & 0x03) << 3);
            if (_o.WillRetain) flags |= 0x20;
        }
        if (_o.CleanSession) flags |= 0x02;

        var b = new MqttPacketBuilder()
            .Str("MQTT")
            .Byte(4)                  // 协议级别：3.1.1
            .Byte(flags)
            .U16(_o.KeepAliveSec)
            .Str(_o.ClientId);

        if (_o.WillTopic is not null)
        {
            b.Str(_o.WillTopic).Str(_o.WillPayload ?? "");
        }
        if (!string.IsNullOrEmpty(_o.Username)) b.Str(_o.Username!);
        if (!string.IsNullOrEmpty(_o.Password)) b.Str(_o.Password!);

        await MqttCodec.WriteAsync(stream, b.Build(MqttPacketType.Connect), ct);
    }

    private async Task ResubscribeAllAsync(Stream stream, CancellationToken ct)
    {
        foreach (var (filter, qos) in _subscriptions)
        {
            var packet = new MqttPacketBuilder()
                .U16(NextPacketId())
                .Str(filter)
                .Byte(qos)
                .Build(MqttPacketType.Subscribe, 0x02);
            await MqttCodec.WriteAsync(stream, packet, ct);
        }
    }

    private async Task ReceiveLoopAsync(Stream stream, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var packet = await MqttCodec.ReadPacketAsync(stream, ct);
            if (packet is null) return;

            Interlocked.Exchange(ref _lastRxTicks, Environment.TickCount64);

            switch (packet.Type)
            {
                case MqttPacketType.Publish:
                    await HandlePublishAsync(packet, stream, ct);
                    break;

                case MqttPacketType.PubAck:
                    if (packet.Body.Length >= 2)
                    {
                        var pid = (ushort)((packet.Body[0] << 8) | packet.Body[1]);
                        if (_pendingPubAck.TryRemove(pid, out var tcs)) tcs.TrySetResult(true);
                    }
                    break;

                case MqttPacketType.PingResp:
                case MqttPacketType.SubAck:
                case MqttPacketType.UnsubAck:
                    break;
            }
        }
    }

    private async Task HandlePublishAsync(MqttPacket packet, Stream stream, CancellationToken ct)
    {
        var data = MqttPublishData.Parse(packet);

        if (packet.Qos == 1 && data.PacketId != 0)
        {
            var puback = new MqttPacketBuilder().U16(data.PacketId).Build(MqttPacketType.PubAck);
            await MqttCodec.WriteAsync(stream, puback, ct);
        }

        var message = new MqttReceivedMessage
        {
            Topic = data.Topic,
            Payload = data.Payload,
            Qos = packet.Qos,
            Retain = packet.Retain
        };

        try { MessageReceived?.Invoke(message); }
        catch (Exception ex) { _log?.Invoke($"[mqtt] 消息处理异常: {ex.Message}"); }
    }

    private async Task KeepAliveLoopAsync(Stream stream, CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, _o.KeepAliveSec / 2.0));
        try
        {
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(ct))
            {
                var idleMs = Environment.TickCount64 - Interlocked.Read(ref _lastRxTicks);
                if (idleMs > _o.KeepAliveSec * 1500L)
                {
                    _log?.Invoke("[mqtt] 心跳超时，主动断开重连");
                    CloseTransport();     // 触发 ReceiveLoop 抛异常 → 重连
                    return;
                }

                await MqttCodec.WriteAsync(stream,
                    new MqttPacketBuilder().Build(MqttPacketType.PingReq), ct);
            }
        }
        catch (OperationCanceledException) { /* 正常退出 */ }
        catch (Exception ex) { _log?.Invoke($"[mqtt] 心跳线程退出: {ex.Message}"); }
    }

    private async Task SendAsync(Stream stream, byte[] packet)
    {
        await _writeLock.WaitAsync();
        try { await MqttCodec.WriteAsync(stream, packet, CancellationToken.None); }
        finally { _writeLock.Release(); }
    }

    private void SetConnected(bool value, string? reason)
    {
        if (value) _firstConnection.TrySetResult(true);

        if (_connected == value) return;
        _connected = value;
        if (!value) FailPending();
        try { ConnectionChanged?.Invoke(value, reason); } catch { /* ignore */ }
    }

    private void FailPending()
    {
        foreach (var key in _pendingPubAck.Keys)
            if (_pendingPubAck.TryRemove(key, out var tcs)) tcs.TrySetResult(false);
    }

    private void CloseTransport()
    {
        try { _stream?.Dispose(); } catch { /* ignore */ }
        try { _tcp?.Dispose(); } catch { /* ignore */ }
        _stream = null;
        _tcp = null;
    }

    private ushort NextPacketId()
    {
        var v = Interlocked.Increment(ref _packetId) & 0xFFFF;
        return v == 0 ? (ushort)1 : (ushort)v;
    }

    // ── 首次连接等待 ────────────────────────────────────────────────────────

    private readonly TaskCompletionSource<bool> _firstConnection =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 等待首次连接成功，超时返回 false。
    /// 界面靠它给出"连接成功/失败"的明确反馈——不能只等事件，
    /// 因为首次就失败时根本不会有"断开"事件可等（这是之前界面卡在"连接中…"的原因）。
    /// </summary>
    public async Task<bool> WaitFirstConnectionAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (_connected) return true;

        try
        {
            var delay = Task.Delay(timeout, ct);
            var completed = await Task.WhenAny(_firstConnection.Task, delay);
            return completed == _firstConnection.Task && await _firstConnection.Task;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts.Dispose();
        _writeLock.Dispose();
    }
}
