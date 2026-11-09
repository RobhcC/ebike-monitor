using System.Collections.Concurrent;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.Core.App;

/// <summary>
/// 设备注册表：所有上行报文在这里变成"一台设备的当前视图"。
/// 这是上位机唯一的业务真相来源，UI、存储、告警都订阅它的事件，
/// 从而做到"收到一条消息，所有界面同时更新"。
/// </summary>
public sealed class DeviceRegistry
{
    private readonly ConcurrentDictionary<string, DeviceView> _devices = new(StringComparer.Ordinal);
    private readonly SeqGate _gate = new();
    private readonly object _sync = new();

    /// <summary>任意字段变化。</summary>
    public event Action<DeviceView, InboundMessage>? DeviceUpdated;

    /// <summary>新报警（已去重）。</summary>
    public event Action<AlarmRecord>? AlarmRaised;

    /// <summary>新位置点（用于画轨迹）。</summary>
    public event Action<TracePoint>? PositionReported;

    /// <summary>被判为重复报文而丢弃的数量，用于"可靠性"指标统计。</summary>
    public long DuplicateDropped;

    public long AcceptedCount;

    public IReadOnlyList<DeviceView> Snapshot()
        => _devices.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToList();

    public DeviceView? Get(string deviceId)
        => _devices.TryGetValue(deviceId, out var v) ? v : null;

    /// <returns>true=已接受；false=重复或忽略。</returns>
    public bool Handle(InboundMessage message)
    {
        if (message.Kind == MqttTopics.Ack)
        {
            Interlocked.Increment(ref AcceptedCount);
            return true;
        }

        if (!_gate.Accept(message.DeviceId, message.Seq))
        {
            Interlocked.Increment(ref DuplicateDropped);
            return false;
        }

        var device = _devices.GetOrAdd(message.DeviceId, id => new DeviceView
        {
            Id = id,
            FirstSeen = message.RecvAt
        });

        Interlocked.Increment(ref AcceptedCount);

        lock (_sync)
        {
            device.Online = true;
            device.LastSeen = message.RecvAt;
            device.LastSeq = Math.Max(device.LastSeq, message.Seq);

            // 设备时间可能在 GNSS 定位前是错的，这里只做记录，不覆盖接收时间
            switch (message.Payload)
            {
                case HeartbeatMsg hb:
                    device.Battery = hb.Bat;
                    device.Status = hb.Stat;
                    device.Csq = hb.Csq;
                    if (hb.Ver is not null) device.Version = hb.Ver;
                    break;

                case LocationMsg loc:
                    device.Lat = loc.Lat;
                    device.Lon = loc.Lon;
                    device.Acc = loc.Acc;
                    device.Spd = loc.Spd;
                    device.Hdg = loc.Hdg;
                    device.Src = loc.Src;
                    device.Conf = loc.Conf;
                    device.LastFixAt = message.RecvAt;
                    break;

                case AlarmMsg alarm:
                    device.AlarmCount++;
                    device.LastAlarmType = alarm.Type;
                    device.LastAlarmAt = message.RecvAt;
                    device.LastAlarmFeat = alarm.Feat;
                    device.Status = DeviceStatus.Alarm;
                    if (alarm.Lat != 0 || alarm.Lon != 0)
                    {
                        device.Lat = alarm.Lat;
                        device.Lon = alarm.Lon;
                        device.Acc = alarm.Acc;
                        device.Spd = alarm.Spd;
                        device.Src = alarm.Src;
                        device.Conf = alarm.Conf;
                        device.LastFixAt = message.RecvAt;
                    }
                    break;

                case StateMsg state:
                    device.Armed = state.Arm;
                    device.Status = state.Stat;
                    device.Battery = state.Bat;
                    if (state.Ver is not null) device.Version = state.Ver;
                    break;
            }
        }

        DeviceUpdated?.Invoke(device, message);

        if (message.Payload is AlarmMsg a)
        {
            AlarmRaised?.Invoke(new AlarmRecord
            {
                DeviceId = message.DeviceId,
                Type = a.Type,
                DeviceTs = a.Ts,
                RecvAt = message.RecvAt,
                Lat = a.Lat,
                Lon = a.Lon,
                Acc = a.Acc,
                Spd = a.Spd,
                Bat = a.Bat,
                Src = a.Src,
                Conf = a.Conf,
                Seq = a.Seq,
                Feat = a.Feat
            });
        }

        if (UplinkParser.ToTracePoint(message) is { } point && (point.Lat != 0 || point.Lon != 0))
            PositionReported?.Invoke(point);

        return true;
    }

    /// <summary>
    /// 心跳超时判定离线：now - lastSeen &gt; 3×心跳周期。
    /// 4G 模块的 AT MQTT 不一定支持遗嘱消息，所以不能依赖 LWT。
    /// </summary>
    public int SweepOffline(TimeSpan heartbeatInterval, DateTimeOffset now)
    {
        var timeout = heartbeatInterval * 3;
        var changed = 0;

        foreach (var device in _devices.Values)
        {
            if (!device.Online) continue;
            if (now - device.LastSeen <= timeout) continue;

            lock (_sync) device.Online = false;
            changed++;
        }
        return changed;
    }
}
