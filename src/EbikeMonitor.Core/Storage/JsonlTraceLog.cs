using System.Text;
using System.Text.Json;
using EbikeMonitor.Core.Models;

namespace EbikeMonitor.Core.Storage;

/// <summary>
/// 轨迹落盘：JSONL（一行一个点）。
/// 为什么先用 JSONL 而不是 SQLite：
///   · 零依赖，控制台工具和 MAUI 都能用；
///   · 追加写不怕断电，采集测试数据时最稳；
///   · 论文里的轨迹图、误差统计可以直接吃这个文件；
///   · App 端换成 SQLite 时，这个格式就是导入格式。
/// </summary>
public sealed class JsonlTraceLog : IAsyncDisposable
{
    private readonly string _path;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public JsonlTraceLog(string path)
    {
        _path = path;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public string Path_ => _path;

    public async Task AppendAsync(TracePoint point, CancellationToken ct = default)
    {
        var line = MonitorJson.Serialize(point) + "\n";
        await _lock.WaitAsync(ct);
        try { await File.AppendAllTextAsync(_path, line, Encoding.UTF8, ct); }
        finally { _lock.Release(); }
    }

    public static List<TracePoint> Read(string path)
    {
        var list = new List<TracePoint>();
        if (!File.Exists(path)) return list;

        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var point = MonitorJson.Deserialize<TracePoint>(line);
                if (point is not null) list.Add(point);
            }
            catch (JsonException) { /* 跳过坏行，采集现场断电会留下半行 */ }
        }
        return list;
    }

    public async ValueTask DisposeAsync()
    {
        await Task.CompletedTask;
        _lock.Dispose();
    }
}
