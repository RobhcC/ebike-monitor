using EbikeMonitor.Core.Geo;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.Simulator;

/// <summary>
/// 一台被模拟的终端。它不知道 MQTT，也不知道 JSON，
/// 只负责"物理世界"：我在哪、我在动吗、我要报什么警。
/// 这样场景脚本和通信层彻底解耦。
/// </summary>
public sealed class SimDevice
{
    private readonly Random _rng;
    private double _driftNorth;
    private double _driftEast;
    private double _blindSeconds;
    private int _seq;

    public SimDevice(string id, double lat = 31.230418, double lon = 121.473701, int seed = 20261105)
    {
        Id = id;
        Lat = lat;
        Lon = lon;
        _rng = new Random(seed);
    }

    public string Id { get; }

    public double Lat { get; set; }
    public double Lon { get; set; }
    public double Speed { get; set; }
    public double HeadingDeg { get; set; }

    public int Battery { get; set; } = 86;
    public string Status { get; set; } = DeviceStatus.Armed;
    public bool Armed { get; set; } = true;

    /// <summary>GNSS 是否可用（失锁场景把它置 false）。</summary>
    public bool GnssOk { get; set; } = true;

    /// <summary>失锁期间推算误差增长率（米/秒），越大轨迹偏得越离谱。</summary>
    public double DriftGrowth { get; set; } = 2.5;

    /// <summary>场景把要发的告警放在这里，主循环取走并发布。</summary>
    public string? PendingAlarm { get; set; }
    public string? PendingFeat { get; set; }

    public void Advance(double dt)
    {
        if (Speed > 0)
        {
            var dist = Speed * dt;
            var rad = HeadingDeg * Math.PI / 180.0;
            var north = Math.Cos(rad) * dist;
            var east = Math.Sin(rad) * dist;
            (Lat, Lon) = GeoMath.FromEnu(Lat, Lon, east, north);
        }

        if (!GnssOk)
        {
            _blindSeconds += dt;
            _driftNorth += (_rng.NextDouble() - 0.5) * DriftGrowth * dt;
            _driftEast += (_rng.NextDouble() - 0.5) * DriftGrowth * dt;
        }
        else
        {
            _blindSeconds = 0;
            _driftNorth = 0;
            _driftEast = 0;
        }

        // 电池缓慢下降，1 小时 0.4%
        Battery = Math.Max(0, 86 - (int)(_blindSeconds / 3600 * 0.4));
    }

    /// <summary>报表位置：GNSS 有 1.5 m 量级噪声，失锁时用推算位置（带漂移）。</summary>
    private (double Lat, double Lon) ReportedPosition()
    {
        if (GnssOk)
        {
            var east = (_rng.NextDouble() - 0.5) * 3.0;
            var north = (_rng.NextDouble() - 0.5) * 3.0;
            return GeoMath.FromEnu(Lat, Lon, east, north);
        }

        return GeoMath.FromEnu(Lat, Lon, _driftEast, _driftNorth);
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public LocationMsg Location()
    {
        var (lat, lon) = ReportedPosition();
        var accuracy = GnssOk
            ? 2.5 + _rng.NextDouble() * 2.0
            : 8.0 + Math.Sqrt(_driftEast * _driftEast + _driftNorth * _driftNorth) * 1.2;

        return new LocationMsg
        {
            Id = Id,
            Ts = Now(),
            Seq = ++_seq,
            Lat = Math.Round(lat, 6),
            Lon = Math.Round(lon, 6),
            Acc = Math.Round(accuracy, 1),
            Spd = Math.Round(Speed, 2),
            Hdg = Math.Round(HeadingDeg, 0),
            Src = GnssOk ? PosSource.Gnss : PosSource.Dr,
            Conf = Math.Round(GnssOk ? 0.95 : Math.Max(0.2, 0.9 - _blindSeconds / 120.0), 2)
        };
    }

    public HeartbeatMsg Heartbeat() => new()
    {
        Id = Id,
        Ts = Now(),
        Seq = ++_seq,
        Bat = Battery,
        Stat = Status,
        Csq = GnssOk ? 24 : 12,
        Ver = "sim-0.1"
    };

    public StateMsg State() => new()
    {
        Id = Id,
        Ts = Now(),
        Seq = ++_seq,
        Stat = Status,
        Arm = Armed,
        Bat = Battery,
        Fence = true,
        Ver = "sim-0.1"
    };

    /// <summary>取走待发告警；没有则返回 null。告警与轨迹点共用同一套位置。</summary>
    public AlarmMsg? TakeAlarm()
    {
        if (PendingAlarm is null) return null;

        var type = PendingAlarm;
        var feat = PendingFeat;
        PendingAlarm = null;
        PendingFeat = null;

        var (lat, lon) = ReportedPosition();

        return new AlarmMsg
        {
            Id = Id,
            Ts = Now(),
            Seq = ++_seq,
            Type = type,
            Lat = Math.Round(lat, 6),
            Lon = Math.Round(lon, 6),
            Acc = GnssOk ? 3.0 : 12.0,
            Spd = Math.Round(Speed, 2),
            Bat = Battery,
            Src = GnssOk ? PosSource.Gnss : PosSource.Dr,
            Conf = GnssOk ? 0.95 : 0.55,
            Feat = feat
        };
    }
}

public sealed record ScenarioEvent(double At, string Description, Action<SimDevice> Apply);

public sealed class Scenario
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public double DurationSec { get; init; } = 25;
    public List<ScenarioEvent> Events { get; } = new();
}

/// <summary>
/// 预置场景库。每个场景对应论文里的一个测试用例，
/// 参数（速度、阈值、特征值）尽量贴近开题报告 5.4 节的表格。
/// </summary>
public static class ScenarioLibrary
{
    public static readonly string[] Names =
    {
        "push", "lift", "crash", "fence", "blind", "normal"
    };

    public static Scenario? Get(string name) => name.ToLowerInvariant() switch
    {
        "push" => Push(),
        "lift" => Lift(),
        "crash" => Crash(),
        "fence" => Fence(),
        "blind" => Blind(),
        "normal" => Normal(),
        _ => null
    };

    private static Scenario Push()
    {
        var s = new Scenario
        {
            Name = "push",
            Description = "推车：设防静止 → 被推行 → MOVE 报警 → 持续跟踪",
            DurationSec = 24
        };

        s.Events.Add(new ScenarioEvent(0, "进入设防，静止", d => { }));
        s.Events.Add(new ScenarioEvent(3, "有人推车，0.7 m/s 向北", d =>
        {
            d.Speed = 0.7;
            d.HeadingDeg = 0;
            d.Status = DeviceStatus.Alarm;
            d.PendingAlarm = AlarmTypes.Move;
            d.PendingFeat = "Δ|a|=52mg; 窗口方差=0.31; v=0.7m/s 持续4s; Δθ=3°";
        }));
        s.Events.Add(new ScenarioEvent(18, "推行停止", d =>
        {
            d.Speed = 0;
            d.Status = DeviceStatus.Armed;
        }));

        return s;
    }

    private static Scenario Lift()
    {
        var s = new Scenario
        {
            Name = "lift",
            Description = "抬车：短时离地 + 姿态突变 → LIFT 报警",
            DurationSec = 18
        };

        s.Events.Add(new ScenarioEvent(0, "进入设防，静止", d => { }));
        s.Events.Add(new ScenarioEvent(3, "整车被抬起并挪动 3 m", d =>
        {
            var (lat, lon) = GeoMath.FromEnu(d.Lat, d.Lon, 1.8, 2.4);
            d.Lat = lat;
            d.Lon = lon;
            d.Status = DeviceStatus.Alarm;
            d.PendingAlarm = AlarmTypes.Lift;
            d.PendingFeat = "自由落体中断; Δθ=22°; Δ|a|=180mg; 位移3.0m";
        }));
        s.Events.Add(new ScenarioEvent(10, "重新静止", d => d.Status = DeviceStatus.Armed));

        return s;
    }

    private static Scenario Crash()
    {
        var s = new Scenario
        {
            Name = "crash",
            Description = "碰撞：原地短时冲击 → CRASH 报警（位置不变）",
            DurationSec = 15
        };

        s.Events.Add(new ScenarioEvent(0, "进入设防，静止", d => { }));
        s.Events.Add(new ScenarioEvent(3, "被邻车碰撞，冲击 210 mg", d =>
        {
            d.Status = DeviceStatus.Alarm;
            d.PendingAlarm = AlarmTypes.Crash;
            d.PendingFeat = "峰值210mg; 持续时间120ms; 位移<0.3m";
        }));
        s.Events.Add(new ScenarioEvent(9, "恢复静止", d => d.Status = DeviceStatus.Armed));

        return s;
    }

    private static Scenario Fence()
    {
        var s = new Scenario
        {
            Name = "fence",
            Description = "围栏越界：以 2 m/s 推出 50 m 围栏 → FENCE 报警",
            DurationSec = 26
        };

        s.Events.Add(new ScenarioEvent(0, "进入设防，静止", d => { }));
        s.Events.Add(new ScenarioEvent(3, "开始移动，2.0 m/s 向东", d =>
        {
            d.Speed = 2.0;
            d.HeadingDeg = 90;
            d.Status = DeviceStatus.Suspect;
        }));
        s.Events.Add(new ScenarioEvent(12, "越界 4 m，触发围栏报警", d =>
        {
            d.Status = DeviceStatus.Alarm;
            d.PendingAlarm = AlarmTypes.Fence;
            d.PendingFeat = "围栏R=50m; 越界+4m; 滞回10m";
        }));
        s.Events.Add(new ScenarioEvent(21, "停止移动", d => d.Speed = 0));

        return s;
    }

    private static Scenario Blind()
    {
        var s = new Scenario
        {
            Name = "blind",
            Description = "GNSS 失锁：地库中 30 s 纯惯导推算，src=I，置信度递减",
            DurationSec = 48
        };

        s.Events.Add(new ScenarioEvent(0, "进入设防，静止", d => { }));
        s.Events.Add(new ScenarioEvent(4, "开始推行，0.9 m/s 向北", d =>
        {
            d.Speed = 0.9;
            d.HeadingDeg = 0;
            d.Status = DeviceStatus.Suspect;
        }));
        s.Events.Add(new ScenarioEvent(8, "进入地库，GNSS 失锁", d =>
        {
            d.GnssOk = false;
            d.DriftGrowth = 3.0;
        }));
        s.Events.Add(new ScenarioEvent(38, "驶出地库，GNSS 恢复", d => d.GnssOk = true));
        s.Events.Add(new ScenarioEvent(42, "停止", d =>
        {
            d.Speed = 0;
            d.Status = DeviceStatus.Armed;
        }));

        return s;
    }

    private static Scenario Normal()
    {
        var s = new Scenario
        {
            Name = "normal",
            Description = "正常骑行：无报警，用于验证长稳与误报（设防静止 ≤1 次/24h）",
            DurationSec = 30
        };

        s.Events.Add(new ScenarioEvent(0, "撤防骑行", d =>
        {
            d.Armed = false;
            d.Status = DeviceStatus.Idle;
            d.Speed = 3.5;
            d.HeadingDeg = 45;
        }));
        s.Events.Add(new ScenarioEvent(12, "停车并设防", d =>
        {
            d.Speed = 0;
            d.Armed = true;
            d.Status = DeviceStatus.Armed;
        }));

        return s;
    }
}
