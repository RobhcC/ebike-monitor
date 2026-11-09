using System.Collections.Concurrent;

namespace EbikeMonitor.App.Services;

/// <summary>
/// 读取打包进 App 的 HTML 资源，并把 three.js 内联进去。
///
/// 为什么内联而不是 &lt;script src="vendor/three.min.js"&gt;：
///   HtmlWebViewSource 在 Windows 上走 NavigateToString，页面来源是 about:blank，
///   相对路径根本解析不到；Android 上又是另一个资源根。把 JS 直接拼进 HTML，
///   两个平台行为完全一致，也不会有"文件找不到就白屏"的情况。
/// </summary>
public static class WebAssets
{
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<string> LoadHtmlAsync(string name)
    {
        var html = await ReadTextAsync(name);

        // 3D 页面需要 three.js，占位符替换一次即可（结果会进缓存）
        if (html.Contains(Tokens.ThreeJs, StringComparison.Ordinal))
        {
            var three = await ReadTextAsync("vendor/three.min.js");
            html = html.Replace(Tokens.ThreeJs, three, StringComparison.Ordinal);
        }

        return html;
    }

    private static async Task<string> ReadTextAsync(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;

        var text = await ReadRawAsync(name);
        Cache[name] = text;
        return text;
    }

    private static async Task<string> ReadRawAsync(string name)
    {
        try
        {
            await using var stream = await FileSystem.OpenAppPackageFileAsync(name);
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync();
        }
        catch
        {
            // 非打包 Windows 下 OpenAppPackageFileAsync 可能失败，直接读 exe 目录
            var path = Path.Combine(AppContext.BaseDirectory, name.Replace('/', Path.DirectorySeparatorChar));
            return await File.ReadAllTextAsync(path);
        }
    }

    private static class Tokens
    {
        public const string ThreeJs = "/*__THREE__*/";
    }
}
