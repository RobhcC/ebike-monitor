using EbikeMonitor.Core.Models;

namespace EbikeMonitor.Core.Geo;

/// <summary>与地图无关的几何运算：距离、方位、围栏、轨迹抽稀。</summary>
public static class GeoMath
{
    private const double EarthRadiusM = 6371008.8;

    private static double ToRad(double deg) => deg * Math.PI / 180.0;

    /// <summary>Haversine 球面距离（米）。城市尺度误差 &lt; 0.5%。</summary>
    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        var dLat = ToRad(lat2 - lat1);
        var dLon = ToRad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2)) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusM * Math.Asin(Math.Min(1.0, Math.Sqrt(a)));
    }

    /// <summary>方位角（0~360，正北为 0，顺时针）。</summary>
    public static double BearingDegrees(double lat1, double lon1, double lat2, double lon2)
    {
        var dLon = ToRad(lon2 - lon1);
        var y = Math.Sin(dLon) * Math.Cos(ToRad(lat2));
        var x = Math.Cos(ToRad(lat1)) * Math.Sin(ToRad(lat2)) -
                Math.Sin(ToRad(lat1)) * Math.Cos(ToRad(lat2)) * Math.Cos(dLon);
        var deg = Math.Atan2(y, x) * 180.0 / Math.PI;
        return (deg + 360.0) % 360.0;
    }

    /// <summary>以 (lat,lon) 为原点，把目标点换算成东/北偏移（米）。</summary>
    public static (double East, double North) ToEnu(double lat0, double lon0, double lat, double lon)
    {
        var north = ToRad(lat - lat0) * EarthRadiusM;
        var east = ToRad(lon - lon0) * EarthRadiusM * Math.Cos(ToRad(lat0));
        return (east, north);
    }

    /// <summary>由东/北偏移反算经纬度（失锁推算/围栏判定的逆运算）。</summary>
    public static (double Lat, double Lon) FromEnu(double lat0, double lon0, double eastM, double northM)
    {
        var lat = lat0 + northM / EarthRadiusM * 180.0 / Math.PI;
        var lon = lon0 + eastM / (EarthRadiusM * Math.Cos(ToRad(lat0))) * 180.0 / Math.PI;
        return (lat, lon);
    }

    /// <summary>点是否在圆形围栏内。带返回的越界距离，便于做 10 m 滞回。</summary>
    public static bool InsideFence(double lat, double lon, Fence fence, out double overshootM)
    {
        var d = DistanceMeters(fence.Lat, fence.Lon, lat, lon);
        overshootM = d - fence.RadiusM;
        return overshootM <= 0;
    }

    /// <summary>轨迹总长度（米）。用于"推行距离"这类论文指标。</summary>
    public static double TrackLengthMeters(IReadOnlyList<TracePoint> points)
    {
        double sum = 0;
        for (int i = 1; i < points.Count; i++)
            sum += DistanceMeters(points[i - 1].Lat, points[i - 1].Lon, points[i].Lat, points[i].Lon);
        return sum;
    }

    /// <summary>
    /// Douglas-Peucker 抽稀。渲染 4 万个点会卡死 WebView，抽稀到几百个点视觉上无差别。
    /// </summary>
    public static List<TracePoint> Simplify(IReadOnlyList<TracePoint> points, double toleranceM)
    {
        if (points.Count <= 2) return new List<TracePoint>(points);

        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        SimplifySegment(points, 0, points.Count - 1, toleranceM, keep);

        var result = new List<TracePoint>();
        for (int i = 0; i < points.Count; i++)
            if (keep[i]) result.Add(points[i]);
        return result;
    }

    private static void SimplifySegment(IReadOnlyList<TracePoint> pts, int first, int last,
                                        double tol, bool[] keep)
    {
        if (last <= first + 1) return;

        var a = pts[first];
        var b = pts[last];
        double maxDist = -1;
        int index = -1;

        for (int i = first + 1; i < last; i++)
        {
            var d = PerpendicularDistanceMeters(pts[i], a, b);
            if (d > maxDist)
            {
                maxDist = d;
                index = i;
            }
        }

        if (maxDist > tol && index > 0)
        {
            keep[index] = true;
            SimplifySegment(pts, first, index, tol, keep);
            SimplifySegment(pts, index, last, tol, keep);
        }
    }

    /// <summary>点到线段的垂直距离（米）。平面近似，城市尺度足够。</summary>
    private static double PerpendicularDistanceMeters(TracePoint p, TracePoint a, TracePoint b)
    {
        var (pe, pn) = ToEnu(a.Lat, a.Lon, p.Lat, p.Lon);
        var (be, bn) = ToEnu(a.Lat, a.Lon, b.Lat, b.Lon);

        var dx = be;
        var dy = bn;
        var len2 = dx * dx + dy * dy;

        if (len2 < 1e-9)
            return Math.Sqrt(pe * pe + pn * pn);

        var t = Math.Clamp((pe * dx + pn * dy) / len2, 0, 1);
        var cx = t * dx;
        var cy = t * dy;
        return Math.Sqrt((pe - cx) * (pe - cx) + (pn - cy) * (pn - cy));
    }

    /// <summary>把轨迹按"静止/移动"分段，用于地图上画实线（GNSS）和虚线（推算）。</summary>
    public static List<List<TracePoint>> SplitBySource(IReadOnlyList<TracePoint> points)
    {
        var result = new List<List<TracePoint>>();
        List<TracePoint>? current = null;
        string? currentSrc = null;

        foreach (var p in points)
        {
            if (current is null || p.Src != currentSrc)
            {
                // 新段从上一段的最后一个点接上，避免地图上出现断口
                current = new List<TracePoint>();
                if (result.Count > 0 && result[^1].Count > 0)
                    current.Add(result[^1][^1]);
                current.Add(p);
                currentSrc = p.Src;
                result.Add(current);
            }
            else
            {
                current.Add(p);
            }
        }
        return result;
    }
}
