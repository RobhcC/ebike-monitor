namespace EbikeMonitor.App.Services;

/// <summary>
/// 极简配置存储：一个 key=value 文本文件，读写全程 try/catch。
///
/// 为什么不用 MAUI 自带的 Preferences：
///   Windows 用非打包模式（WindowsPackageType=None）时，Preferences 走的是
///   UnpackagedPreferencesImplementation，它的静态构造在部分环境会抛
///   TypeInitializationException —— 这会让整个 App 在显示窗口之前就崩掉。
///   配置读写属于"锦上添花"的功能，绝不能有能力拦住启动。
///
/// 也不用 JSON：少一个序列化器，就少一类裁剪/AOT 导致的静默失败。
/// 格式就是每行 `key=value`，肉眼可读、可用记事本手改。
/// </summary>
public static class AppSettings
{
    private const string FileName = "settings.conf";

    private static readonly object Gate = new();
    private static Dictionary<string, string>? _cache;
    private static string? _path;

    public static string Get(string key, string fallback)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _cache!.TryGetValue(key, out var value) ? value : fallback;
        }
    }

    public static int GetInt(string key, int fallback)
        => int.TryParse(Get(key, fallback.ToString()), out var value) ? value : fallback;

    public static bool GetBool(string key, bool fallback)
        => bool.TryParse(Get(key, fallback.ToString()), out var value) ? value : fallback;

    public static void Set(string key, string value)
    {
        lock (Gate)
        {
            EnsureLoaded();
            _cache![key] = value;
            Save();
        }
    }

    public static void SetInt(string key, int value) => Set(key, value.ToString());

    /// <summary>配置文件的实际位置，界面上可以显示给用户看。</summary>
    public static string FilePath
    {
        get
        {
            lock (Gate)
            {
                EnsureLoaded();
                return _path!;
            }
        }
    }

    private static void EnsureLoaded()
    {
        if (_cache is not null) return;

        _cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _path = ResolvePath();

        try
        {
            if (!File.Exists(_path)) return;

            foreach (var line in File.ReadAllLines(_path))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

                var index = trimmed.IndexOf('=');
                if (index <= 0) continue;

                _cache[trimmed[..index].Trim()] = trimmed[(index + 1)..].Trim();
            }
        }
        catch
        {
            // 读不出来就用默认值，绝不抛
        }
    }

    private static void Save()
    {
        try
        {
            if (_path is null) return;

            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var lines = _cache!.Select(pair => $"{pair.Key}={pair.Value}");
            File.WriteAllLines(_path, lines);
        }
        catch
        {
            // 存不下去也只是下次启动丢配置，不能影响当前运行
        }
    }

    /// <summary>逐级降级地找一个可写目录。</summary>
    private static string ResolvePath()
    {
        try
        {
            var appData = FileSystem.AppDataDirectory;
            if (!string.IsNullOrWhiteSpace(appData))
                return Path.Combine(appData, FileName);
        }
        catch
        {
            // 某些平台/打包模式下这个属性本身就会抛
        }

        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local))
                return Path.Combine(local, "EbikeMonitor", FileName);
        }
        catch
        {
            // ignore
        }

        return Path.Combine(Path.GetTempPath(), FileName);
    }
}
