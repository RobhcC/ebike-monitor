using System.Text;

namespace EbikeMonitor.Core.Mqtt;

// 说明：MqttReader 是 ref struct，C# 12 不允许它在 async 方法里存活，
// 所以把所有"解析"动作集中到这里的同步静态方法，async 方法只拿结果对象。

public sealed class MqttPublishData
{
    public string Topic { get; init; } = "";
    public ushort PacketId { get; init; }
    public byte[] Payload { get; init; } = Array.Empty<byte>();

    public static MqttPublishData Parse(MqttPacket packet)
    {
        var r = new MqttReader(packet.Body);
        var topic = r.Str();
        var pid = packet.Qos > 0 ? (ushort)r.U16() : (ushort)0;
        return new MqttPublishData
        {
            Topic = topic,
            PacketId = pid,
            Payload = r.Rest().ToArray()
        };
    }
}

public sealed class MqttConnectData
{
    public string ProtocolName { get; init; } = "";
    public byte Level { get; init; }
    public byte Flags { get; init; }
    public ushort KeepAliveSec { get; init; }
    public string ClientId { get; init; } = "";

    public string? WillTopic { get; init; }
    public byte[]? WillPayload { get; init; }
    public byte WillQos { get; init; }
    public bool WillRetain { get; init; }

    public string? Username { get; init; }
    public string? Password { get; init; }

    public bool CleanSession => (Flags & 0x02) != 0;

    public static MqttConnectData Parse(MqttPacket packet)
    {
        var r = new MqttReader(packet.Body);
        var protocol = r.Str();
        var level = r.Byte();
        var flags = r.Byte();
        var keepAlive = (ushort)r.U16();
        var clientId = r.Str();

        string? willTopic = null;
        byte[]? willPayload = null;
        byte willQos = 0;
        var willRetain = false;

        if ((flags & 0x04) != 0)
        {
            willTopic = r.Str();
            var willText = r.Str();
            willPayload = Encoding.UTF8.GetBytes(willText);
            willQos = (byte)((flags >> 3) & 0x03);
            willRetain = (flags & 0x20) != 0;
        }

        var username = (flags & 0x80) != 0 ? r.Str() : null;
        var password = (flags & 0x40) != 0 ? r.Str() : null;

        return new MqttConnectData
        {
            ProtocolName = protocol,
            Level = level,
            Flags = flags,
            KeepAliveSec = keepAlive,
            ClientId = clientId,
            WillTopic = willTopic,
            WillPayload = willPayload,
            WillQos = willQos,
            WillRetain = willRetain,
            Username = username,
            Password = password
        };
    }
}

public sealed class MqttSubscribeData
{
    public ushort PacketId { get; init; }
    public List<(string Filter, byte Qos)> Filters { get; } = new();

    public static MqttSubscribeData Parse(MqttPacket packet)
    {
        var r = new MqttReader(packet.Body);
        var result = new MqttSubscribeData { PacketId = (ushort)r.U16() };
        while (r.Remaining >= 3)
        {
            var filter = r.Str();
            var qos = r.Byte();
            result.Filters.Add((filter, qos));
        }
        return result;
    }
}
