using System.Text;

namespace EbikeMonitor.Core.Models;

/// <summary>
/// MQTT 主题约定。唯一权威定义，上下位机都必须通过它构造/解析主题，
/// 禁止在业务代码里手拼字符串（拼错一次就是"消息收不到"的一晚上）。
///
/// 放在 Models 下而不是单独的 Protocol 目录：协议主题本身就是协议的"词汇表"，
/// 和报文 DTO、状态常量属于同一层概念，拆开反而要跨目录找。
/// </summary>
public static class MqttTopics
{
    public const string Prefix = "ebike";

    public const string Hb      = "hb";
    public const string Loc     = "loc";
    public const string Alarm   = "alarm";
    public const string State   = "state";
    public const string Ack     = "ack";
    public const string Cmd     = "cmd";
    public const string Cfg     = "cfg";
    public const string Presence = "presence";

    /// <summary>上位机订阅的过滤主题：一个订阅拿到所有设备的所有上行。</summary>
    public const string AllUp = Prefix + "/+/+";

    public static string For(string deviceId, string kind) => $"{Prefix}/{deviceId}/{kind}";

    /// <summary>解析 ebike/{id}/{kind}。失败返回 false。</summary>
    public static bool TryParse(string topic, out string deviceId, out string kind)
    {
        deviceId = "";
        kind = "";
        var parts = topic.Split('/');
        if (parts.Length != 3 || !string.Equals(parts[0], Prefix, StringComparison.Ordinal))
            return false;
        if (parts[1].Length == 0 || parts[2].Length == 0)
            return false;
        deviceId = parts[1];
        kind = parts[2];
        return true;
    }

    public static bool IsUplink(string kind) =>
        kind is Hb or Loc or Alarm or State or Ack or Presence;

    // ── MQTT 通配符匹配（+ 单层，# 多层末尾）────────────────────────────────
    public static bool Matches(string filter, string topic)
    {
        var f = filter.Split('/');
        var t = topic.Split('/');
        for (int i = 0; i < f.Length; i++)
        {
            if (f[i] == "#")
                return i == f.Length - 1;          // # 必须且只能出现在末尾

            if (i >= t.Length)
                return false;

            if (f[i] == "+")
                continue;                          // + 匹配任意单层（含空层）

            if (!string.Equals(f[i], t[i], StringComparison.Ordinal))
                return false;
        }
        return f.Length == t.Length;
    }
}

/// <summary>主题分类统计，用于上位机的"协议自检"。</summary>
public static class TopicStatsHelper
{
    public static string Describe(string topic)
    {
        if (!MqttTopics.TryParse(topic, out var id, out var kind))
            return $"未知主题: {topic}";
        var sb = new StringBuilder();
        sb.Append("设备 ").Append(id).Append(" / ").Append(kind);
        return sb.ToString();
    }
}
