using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.Core.Mqtt;

public sealed class MqttBrokerOptions
{
    public string BindAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 1883;

    /// <summary>单个会话的离线队列上限，超了丢最旧的。</summary>
    public int MaxQueuePerSession { get; set; } = 1000;

    /// <summary>是否校验用户名密码。false = 内网开发直接放行。</summary>
    public bool RequireAuth { get; set; }

    public Dictionary<string, string> Users { get; } = new(StringComparer.Ordinal);

    public Action<string>? Log { get; set; }
}

/// <summary>
/// 迷你 MQTT Broker（教学/离线演示用）。
///
/// 支持的语义：
///   · CONNECT / CONNACK，cleanSession=false 会话续用（sessionPresent）
///   · SUBSCRIBE（+ 与 # 通配符）/ SUBACK，retained 消息订阅即推送
///   · PUBLISH QoS0/1（含 PUBACK），按 min(发布QoS, 订阅QoS) 降级投递
///   · 离线会话缓存 QoS1 消息，重连补发 —— 模拟"手机 App 被系统杀掉后不丢告警"
///   · 遗嘱消息（LWT）：客户端异常断开时发布到 WillTopic
///   · 心跳 PINGREQ/PINGRESP
///
/// 不支持的：QoS2、TLS、集群、ACL 细化。
/// 正式部署请换 EMQX/Mosquitto，本类只是让全链路在没有外网时也能跑通。
/// </summary>
public sealed class MqttLiteBroker : IAsyncDisposable
{
    private sealed record RetainedMessage(byte[] Payload, byte Qos);

    private sealed record QueuedMessage(string Topic, byte[] Payload, byte Qos);

    private sealed class BrokerSession
    {
        public BrokerSession(string clientId) => ClientId = clientId;

        public string ClientId { get; }
        public bool CleanSession { get; set; } = true;
        public bool EverConnected { get; set; }
        public BrokerConnection? Current { get; set; }
        public Dictionary<string, byte> Subscriptions { get; } = new(StringComparer.Ordinal);
        public Queue<QueuedMessage> Queue { get; } = new();

        public string? WillTopic { get; set; }
        public byte[]? WillPayload { get; set; }
        public byte WillQos { get; set; }
        public bool WillRetain { get; set; }
    }

    private sealed class BrokerConnection
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public BrokerConnection(TcpClient tcp)
        {
            Tcp = tcp;
            Stream = tcp.GetStream();
        }

        public TcpClient Tcp { get; }
        public Stream Stream { get; }

        public async Task SendAsync(byte[] packet, CancellationToken ct)
        {
            await _writeLock.WaitAsync(ct);
            try { await MqttCodec.WriteAsync(Stream, packet, ct); }
            finally { _writeLock.Release(); }
        }

        public Task SendPublishAsync(string topic, byte[] payload, byte qos, bool retain,
                                     ushort packetId, CancellationToken ct)
        {
            var builder = new MqttPacketBuilder().Str(topic);
            if (qos > 0) builder.U16(packetId);
            builder.Raw(payload);

            var flags = (byte)((qos << 1) | (retain ? 0x01 : 0x00));
            return SendAsync(builder.Build(MqttPacketType.Publish, flags), ct);
        }

        public void Close()
        {
            try { Stream.Dispose(); } catch { /* ignore */ }
            try { Tcp.Dispose(); } catch { /* ignore */ }
        }
    }

    private readonly MqttBrokerOptions _o;
    private readonly ConcurrentDictionary<string, BrokerSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RetainedMessage> _retained = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();

    private TcpListener? _listener;
    private Task? _acceptTask;
    private int _outPacketId;
    private int _connectionSeq;

    public MqttLiteBroker(MqttBrokerOptions? options = null) => _o = options ?? new MqttBrokerOptions();

    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;

    public int OnlineClientCount =>
        _sessions.Values.Count(s => s.Current is not null);

    public IReadOnlyList<string> SessionSummary() =>
        _sessions.Values
            .Select(s => $"{s.ClientId}({(s.Current is null ? "离线" : "在线")}, 订阅 {s.Subscriptions.Count}, 待补 {s.Queue.Count})")
            .ToList();

    public Task StartAsync(int? port = null)
    {
        var p = port ?? _o.Port;

        _listener = new TcpListener(IPAddress.Parse(_o.BindAddress), p);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
        Log($"Broker 已启动：{_o.BindAddress}:{Port}（Ctrl+C 退出）");
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await _listener!.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex)
            {
                Log($"accept 失败：{ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(tcp, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        tcp.NoDelay = true;
        var conn = new BrokerConnection(tcp);
        var connId = Interlocked.Increment(ref _connectionSeq);

        BrokerSession? session = null;
        string? clientId = null;
        var graceful = false;

        try
        {
            var first = await MqttCodec.ReadPacketAsync(conn.Stream, ct);
            if (first is null || first.Type != MqttPacketType.Connect)
            {
                Log($"#{connId} 首包不是 CONNECT，断开");
                return;
            }

            var connect = MqttConnectData.Parse(first);
            clientId = string.IsNullOrWhiteSpace(connect.ClientId)
                ? "anon-" + Guid.NewGuid().ToString("N")[..8]
                : connect.ClientId;

            if (_o.RequireAuth &&
                (!_o.Users.TryGetValue(clientId, out var expected) || expected != connect.Password))
            {
                await conn.SendAsync(new MqttPacketBuilder().Byte(0).Byte(5)   // 5 = Not authorized
                                        .Build(MqttPacketType.ConnAck), ct);
                Log($"#{connId} 认证失败：{clientId}");
                return;
            }

            bool sessionPresent;

            lock (_sessions)
            {
                if (!_sessions.TryGetValue(clientId, out session))
                {
                    session = new BrokerSession(clientId);
                    _sessions[clientId] = session;
                    sessionPresent = false;
                }
                else
                {
                    sessionPresent = !connect.CleanSession && session.EverConnected;
                    if (connect.CleanSession)
                    {
                        session.Subscriptions.Clear();
                        session.Queue.Clear();
                        sessionPresent = false;
                    }
                }

                session.CleanSession = connect.CleanSession;
                session.EverConnected = true;
                session.WillTopic = connect.WillTopic;
                session.WillPayload = connect.WillPayload;
                session.WillQos = connect.WillQos;
                session.WillRetain = connect.WillRetain;

                var previous = session.Current;
                session.Current = conn;
                previous?.Close();      // 同一 clientId 重复登录，踢掉旧连接
            }

            await conn.SendAsync(new MqttPacketBuilder()
                    .Byte((byte)(sessionPresent ? 1 : 0))
                    .Byte(0)
                    .Build(MqttPacketType.ConnAck), ct);

            Log($"#{connId} 上线：{clientId}（会话续用={sessionPresent}，订阅 {session.Subscriptions.Count} 条）");

            await FlushQueueAsync(session, conn, ct);

            while (!ct.IsCancellationRequested)
            {
                var packet = await MqttCodec.ReadPacketAsync(conn.Stream, ct);
                if (packet is null) break;

                switch (packet.Type)
                {
                    case MqttPacketType.Subscribe:
                        await HandleSubscribeAsync(conn, session, packet, ct);
                        break;

                    case MqttPacketType.Publish:
                        await HandlePublishAsync(conn, packet, ct);
                        break;

                    case MqttPacketType.PingReq:
                        await conn.SendAsync(new MqttPacketBuilder().Build(MqttPacketType.PingResp), ct);
                        break;

                    case MqttPacketType.Disconnect:
                        graceful = true;
                        return;
                }
            }
        }
        catch (OperationCanceledException) { /* 正常停机 */ }
        catch (IOException) { /* 对端断开 */ }
        catch (ObjectDisposedException) { /* 被踢下线 */ }
        catch (Exception ex)
        {
            Log($"#{connId} 异常：{ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            if (session is not null)
            {
                lock (_sessions)
                {
                    if (ReferenceEquals(session.Current, conn)) session.Current = null;

                    if (session.CleanSession)
                    {
                        session.Subscriptions.Clear();
                        session.Queue.Clear();
                        session.EverConnected = false;
                        if (clientId is not null) _sessions.TryRemove(clientId, out _);
                    }
                }
            }

            conn.Close();

            if (!graceful && session?.WillTopic is not null)
            {
                Log($"#{connId} 异常断开，发布遗嘱：{session.WillTopic}");
                await RouteAsync(session.WillTopic, session.WillPayload ?? Array.Empty<byte>(),
                                 session.WillQos, session.WillRetain);
            }

            Log($"#{connId} 下线：{clientId ?? "(未登录)"}");
        }
    }

    private async Task HandleSubscribeAsync(BrokerConnection conn, BrokerSession session,
                                            MqttPacket packet, CancellationToken ct)
    {
        var sub = MqttSubscribeData.Parse(packet);

        lock (session.Subscriptions)
        {
            foreach (var (filter, qos) in sub.Filters)
                session.Subscriptions[filter] = qos;
        }

        var suback = new MqttPacketBuilder().U16(sub.PacketId);
        foreach (var (_, qos) in sub.Filters)
            suback.Byte(Math.Min(qos, (byte)1));
        await conn.SendAsync(suback.Build(MqttPacketType.SubAck), ct);

        // retained 消息：订阅即刻推送（App 冷启动 1 秒内还原设备状态就靠它）
        foreach (var (filter, _) in sub.Filters)
        {
            foreach (var (topic, message) in _retained)
            {
                if (!MqttTopics.Matches(filter, topic)) continue;
                await conn.SendPublishAsync(topic, message.Payload,
                                            Math.Min(message.Qos, (byte)1), true, NextPacketId(), ct);
            }
        }

        Log($"{session.ClientId} 订阅：{string.Join(", ", sub.Filters.Select(f => f.Filter))}");
    }

    private async Task HandlePublishAsync(BrokerConnection conn, MqttPacket packet, CancellationToken ct)
    {
        var data = MqttPublishData.Parse(packet);

        if (packet.Qos == 1 && data.PacketId != 0)
        {
            await conn.SendAsync(new MqttPacketBuilder()
                    .U16(data.PacketId)
                    .Build(MqttPacketType.PubAck), ct);
        }

        await RouteAsync(data.Topic, data.Payload, packet.Qos, packet.Retain);
    }

    private async Task RouteAsync(string topic, byte[] payload, byte qos, bool retain)
    {
        if (retain)
        {
            if (payload.Length == 0) _retained.TryRemove(topic, out _);
            else _retained[topic] = new RetainedMessage(payload, qos);
        }

        foreach (var session in _sessions.Values)
        {
            byte deliverQos = 255;

            lock (session.Subscriptions)
            {
                foreach (var (filter, subQos) in session.Subscriptions)
                {
                    if (!MqttTopics.Matches(filter, topic)) continue;
                    var candidate = Math.Min(qos, subQos);
                    deliverQos = deliverQos == 255 ? candidate : Math.Max(deliverQos, candidate);
                }
            }

            if (deliverQos == 255) continue;

            var conn = session.Current;
            if (conn is not null)
            {
                try
                {
                    await conn.SendPublishAsync(topic, payload, deliverQos, false, NextPacketId(), CancellationToken.None);
                }
                catch
                {
                    // 单个订阅者写失败不影响其他订阅者，连接关闭后走重连
                }
            }
            else if (!session.CleanSession && deliverQos > 0)
            {
                lock (session.Subscriptions)
                {
                    if (session.Queue.Count >= _o.MaxQueuePerSession) session.Queue.Dequeue();
                    session.Queue.Enqueue(new QueuedMessage(topic, payload, deliverQos));
                }
            }
        }
    }

    private async Task FlushQueueAsync(BrokerSession session, BrokerConnection conn, CancellationToken ct)
    {
        List<QueuedMessage> pending;

        lock (session.Subscriptions)
        {
            if (session.Queue.Count == 0) return;
            pending = new List<QueuedMessage>(session.Queue);
            session.Queue.Clear();
        }

        foreach (var message in pending)
            await conn.SendPublishAsync(message.Topic, message.Payload, message.Qos, false, NextPacketId(), ct);

        Log($"{session.ClientId} 补发离线消息 {pending.Count} 条");
    }

    private ushort NextPacketId()
    {
        var value = Interlocked.Increment(ref _outPacketId) & 0xFFFF;
        return (ushort)(value == 0 ? 1 : value);
    }

    private void Log(string message) => _o.Log?.Invoke($"[broker] {message}");

    public async Task StopAsync()
    {
        try { _cts.Cancel(); } catch { /* ignore */ }
        try { _listener?.Stop(); } catch { /* ignore */ }

        if (_acceptTask is not null)
        {
            try { await _acceptTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        }

        foreach (var session in _sessions.Values)
            session.Current?.Close();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts.Dispose();
    }
}
