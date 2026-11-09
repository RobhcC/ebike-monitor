using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace EbikeMonitor.Core.Models;

/// <summary>
/// System.Text.Json 源生成上下文。
/// 为什么必须用源生成：Release 裁剪（trimming）会把反射版的序列化器裁掉，
/// 表现为"字段全 null、不报错"，这是 MAUI 发布包最隐蔽的坑之一。
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HeartbeatMsg))]
[JsonSerializable(typeof(LocationMsg))]
[JsonSerializable(typeof(AlarmMsg))]
[JsonSerializable(typeof(StateMsg))]
[JsonSerializable(typeof(AckMsg))]
[JsonSerializable(typeof(CommandMsg))]
[JsonSerializable(typeof(ConfigMsg))]
[JsonSerializable(typeof(TracePoint))]
[JsonSerializable(typeof(AlarmRecord))]
[JsonSerializable(typeof(Fence))]
public partial class MonitorJsonContext : JsonSerializerContext
{
}

/// <summary>统一的 JSON 编解码入口。禁止在业务代码里直接 new JsonSerializerOptions。</summary>
public static class MonitorJson
{
    private static readonly Dictionary<Type, JsonTypeInfo> _cache = new();

    private static JsonTypeInfo Info(Type t)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(t, out var info)) return info;
            info = MonitorJsonContext.Default.GetTypeInfo(t)
                   ?? throw new NotSupportedException(
                       $"类型 {t.Name} 未注册到 MonitorJsonContext，请在 MonitorJsonContext 上加 [JsonSerializable]。");
            _cache[t] = info;
            return info;
        }
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Info(typeof(T)));

    public static byte[] ToUtf8<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Info(typeof(T)));

    public static T? Deserialize<T>(string json) => (T?)JsonSerializer.Deserialize(json, Info(typeof(T)));

    /// <param name="json">原始报文。</param>
    /// <param name="result">解析结果。</param>
    /// <param name="error">失败原因（中文，直接可打印）。</param>
    public static bool TryDeserialize<T>(string json, out T? result, out string? error)
    {
        try
        {
            result = Deserialize<T>(json);
            error = result is null ? "报文为空" : null;
            return result is not null;
        }
        catch (JsonException ex)
        {
            result = default;
            error = $"JSON 格式错误: {ex.Message}";
            return false;
        }
    }
}

/// <summary>一条已经解析完成的上行消息，带上位机接收时间。</summary>
public sealed class InboundMessage
{
    public required string DeviceId { get; init; }
    public required string Kind { get; init; }
    public required object Payload { get; init; }
    public required int Seq { get; init; }
    public long DeviceTs { get; init; }

    /// <summary>上位机接收时间。设备时间不可信时以它为准。</summary>
    public required DateTimeOffset RecvAt { get; init; }

    public T As<T>() => (T)Payload;
}

/// <summary>上行报文分发器：主题 + JSON → 强类型对象。</summary>
public static class UplinkParser
{
    public static bool TryParse(string topic, string json, DateTimeOffset recvAt,
                                out InboundMessage? msg, out string? error)
    {
        msg = null;
        error = null;

        if (!MqttTopics.TryParse(topic, out var id, out var kind))
        {
            error = $"非法主题: {topic}";
            return false;
        }

        object? payload = kind switch
        {
            MqttTopics.Hb    => MonitorJson.Deserialize<HeartbeatMsg>(json),
            MqttTopics.Loc   => MonitorJson.Deserialize<LocationMsg>(json),
            MqttTopics.Alarm => MonitorJson.Deserialize<AlarmMsg>(json),
            MqttTopics.State => MonitorJson.Deserialize<StateMsg>(json),
            MqttTopics.Ack   => MonitorJson.Deserialize<AckMsg>(json),
            MqttTopics.Presence => MonitorJson.Deserialize<StateMsg>(json),
            _ => null
        };

        if (payload is null)
        {
            error = $"未知消息类型: {kind}";
            return false;
        }

        // 设备自己上报的 id 与主题里的 id 必须一致，不一致说明固件拼错了
        if (payload is UpMessage up && !string.IsNullOrEmpty(up.Id) && up.Id != id)
        {
            error = $"主题 id={id} 与报文 id={up.Id} 不一致";
            return false;
        }

        var upMsg = payload as UpMessage;
        msg = new InboundMessage
        {
            DeviceId = id,
            Kind = kind,
            Payload = payload,
            Seq = upMsg?.Seq ?? 0,
            DeviceTs = upMsg?.Ts ?? 0,
            RecvAt = recvAt
        };
        return true;
    }

    /// <summary>把任意上行报文转成轨迹点；不适用时返回 null。</summary>
    public static TracePoint? ToTracePoint(InboundMessage m) => m.Payload switch
    {
        LocationMsg p => new TracePoint
        {
            Id = m.DeviceId, Ts = p.Ts, Lat = p.Lat, Lon = p.Lon,
            Acc = p.Acc, Spd = p.Spd, Hdg = p.Hdg, Src = p.Src, Conf = p.Conf
        },
        AlarmMsg p => new TracePoint
        {
            Id = m.DeviceId, Ts = p.Ts, Lat = p.Lat, Lon = p.Lon,
            Acc = p.Acc, Spd = p.Spd, Src = p.Src, Conf = p.Conf
        },
        _ => null
    };
}

/// <summary>
/// 序号去重闸门：QoS1 会重复投递，不去重轨迹就会画出"折返线"。
/// 规则：接受 seq 严格大于已见最大值；对乱序到达的历史报文用最近窗口去重。
/// </summary>
public sealed class SeqGate
{
    private readonly Dictionary<string, long> _max = new();
    private readonly Dictionary<string, HashSet<long>> _window = new();

    public bool Accept(string deviceId, int seq)
    {
        lock (_max)
        {
            if (!_max.TryGetValue(deviceId, out var max))
            {
                _max[deviceId] = seq;
                _window[deviceId] = new HashSet<long> { seq };
                return true;
            }

            if (seq > max)
            {
                _max[deviceId] = seq;
                var set = _window[deviceId];
                set.Add(seq);
                if (set.Count > 128) set.RemoveWhere(v => v < max - 128);
                return true;
            }

            // 乱序或重传：窗口内没见过才放行（首次连接补传历史时有意义）
            var w = _window[deviceId];
            if (w.Add(seq))
            {
                if (w.Count > 256) w.RemoveWhere(v => v < max - 256);
                return true;
            }
            return false;
        }
    }

    public long MaxSeq(string deviceId)
    {
        lock (_max) return _max.TryGetValue(deviceId, out var v) ? v : -1;
    }
}
