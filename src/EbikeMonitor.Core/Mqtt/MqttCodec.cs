using System.Buffers;
using System.Text;

namespace EbikeMonitor.Core.Mqtt;

public enum MqttPacketType : byte
{
    Connect     = 1,
    ConnAck     = 2,
    Publish     = 3,
    PubAck      = 4,
    Subscribe   = 8,
    SubAck      = 9,
    Unsubscribe = 10,
    UnsubAck    = 11,
    PingReq     = 12,
    PingResp    = 13,
    Disconnect  = 14
}

/// <summary>一个已拆出"固定头 + 可变头/载荷"的 MQTT 报文。</summary>
public sealed class MqttPacket
{
    public MqttPacketType Type { get; init; }
    public byte Flags { get; init; }
    public byte[] Body { get; init; } = Array.Empty<byte>();

    public byte Qos => (byte)((Flags >> 1) & 0x03);
    public bool Retain => (Flags & 0x01) != 0;
}

/// <summary>
/// MQTT 3.1.1 报文编解码原语。
/// 固定头 = 报文类型(4bit) + 标志(4bit) + 剩余长度(1~4 字节变长整数)
/// 只实现本项目用到的 9 种报文，够连 EMQX / Mosquitto / 自带的迷你 Broker。
/// </summary>
public static class MqttCodec
{
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    public static async Task<MqttPacket?> ReadPacketAsync(Stream s, CancellationToken ct)
    {
        var header = new byte[1];
        if (!await ReadExactAsync(s, header, ct)) return null;

        var length = await ReadRemainingLengthAsync(s, ct);
        if (length < 0) throw new IOException("剩余长度字段非法");
        if (length > MaxBodyBytes) throw new IOException($"报文过大: {length} 字节");

        var body = new byte[length];
        if (length > 0 && !await ReadExactAsync(s, body, ct))
            throw new IOException("报文被截断");

        return new MqttPacket
        {
            Type = (MqttPacketType)(header[0] >> 4),
            Flags = (byte)(header[0] & 0x0F),
            Body = body
        };
    }

    public static async Task WriteAsync(Stream s, byte[] packet, CancellationToken ct)
        => await s.WriteAsync(packet.AsMemory(), ct);

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(offset), ct);
            if (n <= 0) return false;
            offset += n;
        }
        return true;
    }

    private static async Task<int> ReadRemainingLengthAsync(Stream s, CancellationToken ct)
    {
        var multiplier = 1;
        var value = 0;
        var one = new byte[1];

        for (var i = 0; i < 4; i++)
        {
            if (!await ReadExactAsync(s, one, ct)) return -1;
            value += (one[0] & 0x7F) * multiplier;
            if ((one[0] & 0x80) == 0) return value;
            multiplier *= 128;
        }
        return -1;
    }
}

/// <summary>按顺序拼装报文体的工具。</summary>
public sealed class MqttPacketBuilder
{
    private readonly ArrayBufferWriter<byte> _body = new();

    public MqttPacketBuilder Byte(byte v)
    {
        var span = _body.GetSpan(1);
        span[0] = v;
        _body.Advance(1);
        return this;
    }

    public MqttPacketBuilder U16(int v)
    {
        var span = _body.GetSpan(2);
        span[0] = (byte)(v >> 8);
        span[1] = (byte)v;
        _body.Advance(2);
        return this;
    }

    /// <summary>MQTT 字符串：2 字节大端长度 + UTF-8 内容。</summary>
    public MqttPacketBuilder Str(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        U16(bytes.Length);
        var span = _body.GetSpan(bytes.Length);
        bytes.CopyTo(span);
        _body.Advance(bytes.Length);
        return this;
    }

    public MqttPacketBuilder Raw(ReadOnlySpan<byte> data)
    {
        var span = _body.GetSpan(data.Length);
        data.CopyTo(span);
        _body.Advance(data.Length);
        return this;
    }

    public byte[] Build(MqttPacketType type, byte flags = 0)
    {
        var body = _body.WrittenSpan;
        var result = new byte[body.Length + 5];
        var pos = 0;

        result[pos++] = (byte)(((byte)type << 4) | (flags & 0x0F));

        var len = body.Length;
        do
        {
            var digit = (byte)(len % 128);
            len /= 128;
            if (len > 0) digit |= 0x80;
            result[pos++] = digit;
        } while (len > 0);

        body.CopyTo(result.AsSpan(pos));
        return pos + body.Length == result.Length ? result : result[..(pos + body.Length)];
    }
}

/// <summary>顺序读取报文体的工具（只在同步解析路径中使用）。</summary>
public ref struct MqttReader
{
    private readonly ReadOnlySpan<byte> _span;
    private int _pos;

    public MqttReader(ReadOnlySpan<byte> span)
    {
        _span = span;
        _pos = 0;
    }

    public int Remaining => _span.Length - _pos;

    public byte Byte() => _span[_pos++];

    public int U16()
    {
        var v = (_span[_pos] << 8) | _span[_pos + 1];
        _pos += 2;
        return v;
    }

    public string Str()
    {
        var len = U16();
        if (len < 0 || _pos + len > _span.Length) throw new IOException("字符串越界");
        var s = Encoding.UTF8.GetString(_span.Slice(_pos, len));
        _pos += len;
        return s;
    }

    public ReadOnlySpan<byte> Rest()
    {
        var rest = _span[_pos..];
        _pos = _span.Length;
        return rest;
    }
}
