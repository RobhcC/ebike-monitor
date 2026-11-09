using System.Text.Json.Serialization;

namespace EbikeMonitor.Core.Models;

// ─────────────────────────────────────────────────────────────────────────────
// 协议常量：上下位机共享的"词汇表"。改这里必须同步改文档 docs/protocol.md。
// ─────────────────────────────────────────────────────────────────────────────

public static class AlarmTypes
{
    public const string Move   = "MOVE";    // 推车（持续移动）
    public const string Lift   = "LIFT";    // 抬车（姿态突变 + 离地）
    public const string Crash  = "CRASH";   // 碰撞（短时冲击）
    public const string Fall   = "FALL";    // 倾倒（姿态大角度变化后静止）
    public const string Fence  = "FENCE";   // 电子围栏越界
    public const string BatLow = "BATLOW";  // 低电
    public const string Tamper = "TAMPER";  // 拆卸 / 断电

    public static string ToChinese(string type) => type switch
    {
        Move   => "推车移动",
        Lift   => "抬车",
        Crash  => "碰撞",
        Fall   => "倾倒",
        Fence  => "围栏越界",
        BatLow => "低电",
        Tamper => "拆卸",
        _      => type
    };
}

public static class DeviceStatus
{
    public const string Idle    = "IDLE";     // 撤防
    public const string Armed   = "ARMED";    // 设防
    public const string Suspect = "SUSPECT";  // 疑似（窗口确认中）
    public const string Alarm   = "ALARM";    // 报警
    public const string LowBat  = "LOWBAT";   // 低电
    public const string Offline = "OFFLINE";  // 在线状态派生，不由设备上报

    public static string ToChinese(string status) => status switch
    {
        Idle    => "撤防",
        Armed   => "设防",
        Suspect => "疑似",
        Alarm   => "报警",
        LowBat  => "低电",
        Offline => "离线",
        _       => status
    };
}

/// <summary>位置来源：G=GNSS 定位，I=IMU 航位推算，C=缓存补传。</summary>
public static class PosSource
{
    public const string Gnss = "G";
    public const string Dr   = "I";
    public const string Cache = "C";

    public static bool IsInferred(string? src) => src == Dr;
}

public static class Commands
{
    public const string Arm    = "ARM";
    public const string Disarm = "DISARM";
    public const string Locate = "LOCATE";
    public const string Reboot = "REBOOT";

    public static string ToChinese(string cmd) => cmd switch
    {
        Arm    => "设防",
        Disarm => "撤防",
        Locate => "立即定位",
        Reboot => "重启",
        _      => cmd
    };
}

// ─────────────────────────────────────────────────────────────────────────────
// 上行报文（终端 → 上位机）。字段名刻意用短键，省 Cat.1 流量。
// ─────────────────────────────────────────────────────────────────────────────

public abstract class UpMessage
{
    /// <summary>设备编号，如 EB001。</summary>
    [JsonPropertyName("id")] public string Id { get; set; } = "";

    /// <summary>设备侧时间戳（Unix 秒）。GNSS 未定位前可能不可信，见 RecvTs。</summary>
    [JsonPropertyName("ts")] public long Ts { get; set; }

    /// <summary>设备侧单调递增序号，用于去重。</summary>
    [JsonPropertyName("seq")] public int Seq { get; set; }
}

public sealed class HeartbeatMsg : UpMessage
{
    [JsonPropertyName("bat")] public int Bat { get; set; }
    [JsonPropertyName("stat")] public string Stat { get; set; } = DeviceStatus.Armed;
    [JsonPropertyName("csq")] public int Csq { get; set; }
    [JsonPropertyName("ver")] public string? Ver { get; set; }
}

public sealed class LocationMsg : UpMessage
{
    [JsonPropertyName("lat")] public double Lat { get; set; }
    [JsonPropertyName("lon")] public double Lon { get; set; }
    /// <summary>水平精度（米），对应 EKF 输出的置信半径。</summary>
    [JsonPropertyName("acc")] public double Acc { get; set; }
    [JsonPropertyName("spd")] public double Spd { get; set; }
    [JsonPropertyName("hdg")] public double Hdg { get; set; }
    [JsonPropertyName("src")] public string Src { get; set; } = PosSource.Gnss;
    [JsonPropertyName("conf")] public double Conf { get; set; } = 1.0;
}

public sealed class AlarmMsg : UpMessage
{
    [JsonPropertyName("type")] public string Type { get; set; } = AlarmTypes.Move;
    [JsonPropertyName("lat")] public double Lat { get; set; }
    [JsonPropertyName("lon")] public double Lon { get; set; }
    [JsonPropertyName("acc")] public double Acc { get; set; }
    [JsonPropertyName("spd")] public double Spd { get; set; }
    [JsonPropertyName("bat")] public int Bat { get; set; }
    [JsonPropertyName("src")] public string Src { get; set; } = PosSource.Gnss;
    [JsonPropertyName("conf")] public double Conf { get; set; } = 1.0;
    /// <summary>触发报警的原始特征，便于答辩时解释"为什么判成推车"。</summary>
    [JsonPropertyName("feat")] public string? Feat { get; set; }
}

/// <summary>状态快照，retained 发布：App 冷启动订阅后 1 秒内即可还原全部设备。</summary>
public sealed class StateMsg : UpMessage
{
    [JsonPropertyName("stat")] public string Stat { get; set; } = DeviceStatus.Armed;
    [JsonPropertyName("arm")] public bool Arm { get; set; } = true;
    [JsonPropertyName("bat")] public int Bat { get; set; }
    [JsonPropertyName("fence")] public bool Fence { get; set; }
    [JsonPropertyName("ver")] public string? Ver { get; set; }
}

public sealed class AckMsg : UpMessage
{
    [JsonPropertyName("cmdId")] public string CmdId { get; set; } = "";
    [JsonPropertyName("code")] public int Code { get; set; } = 0;
    [JsonPropertyName("msg")] public string? Msg { get; set; }
}

// ─────────────────────────────────────────────────────────────────────────────
// 下行报文（上位机 → 终端）
// ─────────────────────────────────────────────────────────────────────────────

public sealed class CommandMsg
{
    [JsonPropertyName("cmdId")] public string CmdId { get; set; } = "";
    [JsonPropertyName("cmd")] public string Cmd { get; set; } = Commands.Arm;
    [JsonPropertyName("ts")] public long Ts { get; set; }
}

public sealed class ConfigMsg
{
    [JsonPropertyName("cmdId")] public string CmdId { get; set; } = "";
    /// <summary>异动判定阈值（mg），默认 40。</summary>
    [JsonPropertyName("thrMg")] public int? ThrMg { get; set; }
    /// <summary>围栏半径（米）。</summary>
    [JsonPropertyName("fenceR")] public int? FenceR { get; set; }
    /// <summary>设防心跳间隔（秒）。</summary>
    [JsonPropertyName("hbS")] public int? HbSec { get; set; }
    /// <summary>静态定位间隔（分钟）。</summary>
    [JsonPropertyName("locMin")] public int? LocMin { get; set; }
}

// ─────────────────────────────────────────────────────────────────────────────
// 视图模型 / 存储结构
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>上位机内存中一台设备的实时视图。UI 与存储都以它为准。</summary>
public sealed class DeviceView
{
    public string Id { get; init; } = "";
    public bool Online { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset FirstSeen { get; set; }

    public int Battery { get; set; } = -1;
    public string Status { get; set; } = DeviceStatus.Idle;
    public bool Armed { get; set; }
    public int Csq { get; set; } = -1;
    public string? Version { get; set; }

    public double Lat { get; set; }
    public double Lon { get; set; }
    public double Acc { get; set; }
    public double Spd { get; set; }
    public double Hdg { get; set; }
    public string Src { get; set; } = PosSource.Gnss;
    public double Conf { get; set; }
    public DateTimeOffset? LastFixAt { get; set; }

    public long LastSeq { get; set; }
    public int AlarmCount { get; set; }
    public string? LastAlarmType { get; set; }
    public DateTimeOffset? LastAlarmAt { get; set; }
    public string? LastAlarmFeat { get; set; }

    public bool HasPosition => Lat != 0 || Lon != 0;
}

/// <summary>一个轨迹点。JSONL 落盘与地图绘制共用。</summary>
public sealed class TracePoint
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("ts")] public long Ts { get; set; }
    [JsonPropertyName("lat")] public double Lat { get; set; }
    [JsonPropertyName("lon")] public double Lon { get; set; }
    [JsonPropertyName("acc")] public double Acc { get; set; }
    [JsonPropertyName("spd")] public double Spd { get; set; }
    [JsonPropertyName("hdg")] public double Hdg { get; set; }
    [JsonPropertyName("src")] public string Src { get; set; } = PosSource.Gnss;
    [JsonPropertyName("conf")] public double Conf { get; set; } = 1.0;

    public DateTimeOffset When => DateTimeOffset.FromUnixTimeSeconds(Ts);
}

/// <summary>报警记录（上位机侧，含接收时间）。</summary>
public sealed class AlarmRecord
{
    public string DeviceId { get; set; } = "";
    public string Type { get; set; } = "";
    public long DeviceTs { get; set; }
    public DateTimeOffset RecvAt { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double Acc { get; set; }
    public double Spd { get; set; }
    public int Bat { get; set; }
    public string Src { get; set; } = PosSource.Gnss;
    public double Conf { get; set; }
    public int Seq { get; set; }
    public string? Feat { get; set; }
}

public sealed class Fence
{
    public double Lat { get; set; }
    public double Lon { get; set; }
    public int RadiusM { get; set; } = 50;
}
