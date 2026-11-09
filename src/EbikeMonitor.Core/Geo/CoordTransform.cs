namespace EbikeMonitor.Core.Geo;

/// <summary>
/// 坐标系转换。这是国内地图必须过的一关：
///   GNSS 输出 WGS-84 → 高德/腾讯/微信JS 用 GCJ-02（火星坐标）→ 百度用 BD-09。
/// 直接把 WGS-84 的点画在高德瓦片上，会有 50~500 m 的固定偏移，
/// 答辩时"车停在楼里、图钉在马路上"就是这个问题。
///
/// 天地图（CGCS2000）与 OSM/Leaflet 默认瓦片是 WGS-84 系，不需要转换。
/// </summary>
public static class CoordTransform
{
    private const double A = 6378245.0;                 // 克拉索夫斯基椭球长半轴
    private const double EE = 0.00669342162296594323;   // 偏心率平方
    private const double XPi = Math.PI * 3000.0 / 180.0;

    /// <summary>粗略判断是否在中国境外（境外不做偏移）。</summary>
    public static bool OutOfChina(double lat, double lon) =>
        lon < 73.66 || lon > 135.05 || lat < 3.86 || lat > 53.55;

    // ── WGS-84 ↔ GCJ-02 ──────────────────────────────────────────────────────

    public static (double Lat, double Lon) Wgs84ToGcj02(double lat, double lon)
    {
        if (OutOfChina(lat, lon)) return (lat, lon);

        var dLat = TransformLat(lon - 105.0, lat - 35.0);
        var dLon = TransformLon(lon - 105.0, lat - 35.0);

        var radLat = lat / 180.0 * Math.PI;
        var magic = Math.Sin(radLat);
        magic = 1 - EE * magic * magic;
        var sqrtMagic = Math.Sqrt(magic);

        dLat = dLat * 180.0 / (A * (1 - EE) / (magic * sqrtMagic) * Math.PI);
        dLon = dLon * 180.0 / (A / sqrtMagic * Math.Cos(radLat) * Math.PI);

        return (lat + dLat, lon + dLon);
    }

    /// <summary>GCJ-02 → WGS-84，用不动点迭代反解，3 次迭代后误差 &lt; 0.1 m。</summary>
    public static (double Lat, double Lon) Gcj02ToWgs84(double lat, double lon)
    {
        if (OutOfChina(lat, lon)) return (lat, lon);

        var wgsLat = lat;
        var wgsLon = lon;
        for (int i = 0; i < 3; i++)
        {
            var (gLat, gLon) = Wgs84ToGcj02(wgsLat, wgsLon);
            wgsLat -= gLat - lat;
            wgsLon -= gLon - lon;
        }
        return (wgsLat, wgsLon);
    }

    // ── GCJ-02 ↔ BD-09 ───────────────────────────────────────────────────────

    public static (double Lat, double Lon) Gcj02ToBd09(double lat, double lon)
    {
        var z = Math.Sqrt(lon * lon + lat * lat) + 0.00002 * Math.Sin(lat * XPi);
        var theta = Math.Atan2(lat, lon) + 0.000003 * Math.Cos(lon * XPi);
        return (z * Math.Sin(theta) + 0.006, z * Math.Cos(theta) + 0.0065);
    }

    public static (double Lat, double Lon) Bd09ToGcj02(double lat, double lon)
    {
        var x = lon - 0.0065;
        var y = lat - 0.006;
        var z = Math.Sqrt(x * x + y * y) - 0.00002 * Math.Sin(y * XPi);
        var theta = Math.Atan2(y, x) - 0.000003 * Math.Cos(x * XPi);
        return (z * Math.Sin(theta), z * Math.Cos(theta));
    }

    public static (double Lat, double Lon) Wgs84ToBd09(double lat, double lon)
    {
        var (gLat, gLon) = Wgs84ToGcj02(lat, lon);
        return Gcj02ToBd09(gLat, gLon);
    }

    // ── 内部偏移函数（公开算法，勿改常数）──────────────────────────────────

    private static double TransformLat(double x, double y)
    {
        var ret = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * Math.Sqrt(Math.Abs(x));
        ret += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
        ret += (20.0 * Math.Sin(y * Math.PI) + 40.0 * Math.Sin(y / 3.0 * Math.PI)) * 2.0 / 3.0;
        ret += (160.0 * Math.Sin(y / 12.0 * Math.PI) + 320 * Math.Sin(y * Math.PI / 30.0)) * 2.0 / 3.0;
        return ret;
    }

    private static double TransformLon(double x, double y)
    {
        var ret = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * Math.Sqrt(Math.Abs(x));
        ret += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
        ret += (20.0 * Math.Sin(x * Math.PI) + 40.0 * Math.Sin(x / 3.0 * Math.PI)) * 2.0 / 3.0;
        ret += (150.0 * Math.Sin(x / 12.0 * Math.PI) + 300.0 * Math.Sin(x / 30.0 * Math.PI)) * 2.0 / 3.0;
        return ret;
    }
}
