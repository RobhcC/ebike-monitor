namespace EbikeMonitor.Core.Cli;

/// <summary>极简命令行解析：支持 --key value 与 --flag。避免为三个小工具引第三方库。</summary>
public sealed class CliArgs
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public static CliArgs Parse(string[] args, params string[] valueLessFlags)
    {
        var result = new CliArgs();
        var flagSet = new HashSet<string>(valueLessFlags, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--")) continue;

            var next = i + 1 < args.Length ? args[i + 1] : null;
            var hasValue = next is not null && !next.StartsWith("--");

            if (flagSet.Contains(arg) || !hasValue)
            {
                result._flags.Add(arg);
                continue;
            }

            result._values[arg] = next!;
            i++;
        }

        return result;
    }

    public bool Has(string name) => _flags.Contains(name) || _values.ContainsKey(name);

    public string Str(string name, string fallback)
        => _values.TryGetValue(name, out var v) ? v : fallback;

    public int Int(string name, int fallback)
        => _values.TryGetValue(name, out var v) && int.TryParse(v, out var n) ? n : fallback;

    public double Dbl(string name, double fallback)
        => _values.TryGetValue(name, out var v) && double.TryParse(v, out var n) ? n : fallback;

    public static (string Host, int Port) SplitHostPort(string value, int defaultPort = 1883)
    {
        var idx = value.LastIndexOf(':');
        if (idx <= 0) return (value, defaultPort);
        return int.TryParse(value[(idx + 1)..], out var port)
            ? (value[..idx], port)
            : (value, defaultPort);
    }
}
