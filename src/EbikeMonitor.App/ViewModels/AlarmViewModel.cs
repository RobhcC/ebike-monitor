using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EbikeMonitor.App.Services;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.App.ViewModels;

/// <summary>一行告警。</summary>
public sealed record AlarmRow(
    string Time,
    string DeviceId,
    string Type,
    string Position,
    string Feature,
    string Accuracy,
    string RawType)
{
    public Color TypeColor => RawType == AlarmTypes.BatLow
        ? Color.FromArgb("#FF9500")
        : Color.FromArgb("#FF3B30");

    public Color TypeBackground => RawType == AlarmTypes.BatLow
        ? Color.FromArgb("#FFF4E5")
        : Color.FromArgb("#FFEBEA");

    public string Glyph => RawType switch
    {
        AlarmTypes.Move => Controls.Icons.Navigation,
        AlarmTypes.Lift => Controls.Icons.ArrowUpRight,
        AlarmTypes.Crash => Controls.Icons.Zap,
        AlarmTypes.Fall => Controls.Icons.TriangleAlert,
        AlarmTypes.Fence => Controls.Icons.Route,
        AlarmTypes.BatLow => Controls.Icons.BatteryLow,
        AlarmTypes.Tamper => Controls.Icons.ShieldAlert,
        _ => Controls.Icons.CircleAlert
    };

    public string Subtitle => $"{DeviceId} · {Accuracy}";

    public bool IsMove => RawType is AlarmTypes.Move or AlarmTypes.Lift or AlarmTypes.Crash
        or AlarmTypes.Fall or AlarmTypes.Fence or AlarmTypes.Tamper;
}

/// <summary>告警页：最近 N 条告警 + 分段筛选。</summary>
public sealed partial class AlarmViewModel : ObservableObject
{
    private readonly MonitorHub _hub;
    private int _total;
    private int _moveCount;

    [ObservableProperty]
    private int _filterIndex;

    public AlarmViewModel(MonitorHub hub)
    {
        _hub = hub;

        foreach (var alarm in hub.Alarms) Add(alarm);

        hub.AlarmArrived += alarm => MainThread.BeginInvokeOnMainThread(() => Add(alarm));
    }

    public ObservableCollection<AlarmRow> Alarms { get; } = new();

    public ObservableCollection<AlarmRow> VisibleAlarms { get; } = new();

    public string Summary => _total == 0 ? "最近没有异常" : $"共 {_total} 条记录";

    public string CountBadge => _total == 0 ? "" : _total > 99 ? "99+" : _total.ToString();

    public bool HasAlarms => _total > 0;

    public string EmptyTitle => FilterIndex == 1 ? "没有移动类告警" : "暂无告警";

    public string EmptyHint => "设防状态下车辆被移动时，会出现在这里";

    [RelayCommand]
    private void Clear()
    {
        Alarms.Clear();
        VisibleAlarms.Clear();
        _total = 0;
        _moveCount = 0;
        NotifyStats();
    }

    private void Add(AlarmRecord alarm)
    {
        var position = alarm.Lat == 0 && alarm.Lon == 0
            ? "无定位"
            : $"{alarm.Lat:F5}, {alarm.Lon:F5}";

        var row = new AlarmRow(
            alarm.RecvAt.LocalDateTime.ToString("MM-dd HH:mm:ss"),
            alarm.DeviceId,
            AlarmTypes.ToChinese(alarm.Type),
            position,
            alarm.Feat ?? "—",
            $"±{alarm.Acc:F1} m",
            alarm.Type);

        Alarms.Insert(0, row);
        if (row.IsMove) _moveCount++;

        _total++;
        if (Alarms.Count > 300) Alarms.RemoveAt(Alarms.Count - 1);

        ApplyFilter();
        NotifyStats();
    }

    /// <summary>按当前筛选条件重建可见列表。切分段和来新告警时都会走到这里。</summary>
    public void ApplyFilter()
    {
        VisibleAlarms.Clear();
        foreach (var row in Alarms)
        {
            if (FilterIndex == 1 && !row.IsMove) continue;
            if (FilterIndex == 2 && row.RawType != AlarmTypes.BatLow) continue;
            VisibleAlarms.Add(row);
        }
    }

    private void NotifyStats()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(CountBadge));
        OnPropertyChanged(nameof(HasAlarms));
        OnPropertyChanged(nameof(EmptyTitle));
    }
}
