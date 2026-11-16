namespace NetworkDiagnostic.Core.Utils;

/// <summary>
/// A geographic view window: the coordinate at the center of the map plus the latitude /
/// longitude span (in degrees) visible across it. Produced by
/// <see cref="GeoProjection.FrameRoute"/> and consumed by
/// <see cref="GeoProjection.ProjectInView"/>.
/// </summary>
public sealed record RouteView(double CenterLat, double CenterLon, double LatSpan, double LonSpan);

/// <summary>
/// Pure equirectangular (plate carrée) map projection and route framing math. No I/O,
/// fully testable. Latitudes are clamped to ±<see cref="MaxLatitude"/> degrees (the usual
/// web-map limit, avoiding the degenerate pole rows) and longitudes are normalized into
/// the [-180, 180) range, so 190° and -170° project to the same meridian.
/// </summary>
public static class GeoProjection
{
    /// <summary>Latitudes beyond this magnitude are clamped before projection.</summary>
    public const double MaxLatitude = 85.0;

    /// <summary>Latitude span of the whole-world view (twice <see cref="MaxLatitude"/>).</summary>
    public const double WorldLatSpan = MaxLatitude * 2;

    /// <summary>Longitude span of the whole-world view.</summary>
    public const double WorldLonSpan = 360.0;

    /// <summary>The whole-world view: centered on the equator / prime meridian.</summary>
    public static RouteView World => new(0, 0, WorldLatSpan, WorldLonSpan);

    /// <summary>Clamps a latitude to the projectable range ±<see cref="MaxLatitude"/>.</summary>
    public static double ClampLatitude(double latitude) => Math.Clamp(latitude, -MaxLatitude, MaxLatitude);

    /// <summary>Wraps a longitude into the [-180, 180) range.</summary>
    public static double NormalizeLongitude(double longitude)
    {
        var wrapped = (longitude + 180.0) % 360.0;
        if (wrapped < 0) wrapped += 360.0;
        return wrapped - 180.0;
    }

    /// <summary>
    /// Projects a coordinate onto a <paramref name="width"/> × <paramref name="height"/>
    /// canvas showing the whole world: the equator / prime meridian lands at the center,
    /// +85° at the top edge and -180° at the left edge.
    /// </summary>
    public static (double X, double Y) Project(double lat, double lon, double width, double height) =>
        ProjectInView(lat, lon, World, width, height);

    /// <summary>
    /// Projects a coordinate into an arbitrary <paramref name="view"/> window. Points
    /// outside the window project outside the canvas (callers may clip or ignore them);
    /// the longitude offset is wrap-aware so a view straddling the antimeridian still
    /// places its points correctly.
    /// </summary>
    public static (double X, double Y) ProjectInView(double lat, double lon, RouteView view, double width, double height)
    {
        var lonSpan = view.LonSpan <= 0 ? WorldLonSpan : view.LonSpan;
        var latSpan = view.LatSpan <= 0 ? WorldLatSpan : view.LatSpan;
        var left = view.CenterLon - lonSpan / 2.0;
        var lonOffset = (NormalizeLongitude(lon) - left) % 360.0;
        if (lonOffset < 0) lonOffset += 360.0;
        var x = lonOffset / lonSpan * width;
        var top = view.CenterLat + latSpan / 2.0;
        var y = (top - ClampLatitude(lat)) / latSpan * height;
        return (x, y);
    }

    /// <summary>
    /// Computes a padded bounding view for a route so the map zooms to the route instead
    /// of always showing the whole world. An empty route yields the whole-world view; a
    /// single point (or several identical points) yields a view centered on it with a
    /// span of <paramref name="minSpanDegrees"/>. Otherwise the span is the route's
    /// bounding box grown by <paramref name="paddingFraction"/> of the span on every side,
    /// never smaller than <paramref name="minSpanDegrees"/> and never larger than the
    /// whole world. Longitude framing uses the naive min/max box (routes crossing the
    /// antimeridian frame the long way around).
    /// </summary>
    public static RouteView FrameRoute(
        IReadOnlyList<(double Lat, double Lon)> points,
        double paddingFraction = 0.2,
        double minSpanDegrees = 5.0)
    {
        if (points is null || points.Count == 0) return World;

        var minLat = double.MaxValue;
        var maxLat = double.MinValue;
        var minLon = double.MaxValue;
        var maxLon = double.MinValue;
        foreach (var (lat, lon) in points)
        {
            var clampedLat = ClampLatitude(lat);
            var normalizedLon = NormalizeLongitude(lon);
            minLat = Math.Min(minLat, clampedLat);
            maxLat = Math.Max(maxLat, clampedLat);
            minLon = Math.Min(minLon, normalizedLon);
            maxLon = Math.Max(maxLon, normalizedLon);
        }

        var grow = 1.0 + 2.0 * Math.Max(0.0, paddingFraction);
        var latSpan = Math.Clamp(Math.Max((maxLat - minLat) * grow, minSpanDegrees), minSpanDegrees, WorldLatSpan);
        var lonSpan = Math.Clamp(Math.Max((maxLon - minLon) * grow, minSpanDegrees), minSpanDegrees, WorldLonSpan);

        var centerLat = (minLat + maxLat) / 2.0;
        // Keep the whole window inside the projectable latitude band when it is smaller than it.
        if (latSpan < WorldLatSpan)
            centerLat = Math.Clamp(centerLat, -MaxLatitude + latSpan / 2.0, MaxLatitude - latSpan / 2.0);
        var centerLon = lonSpan >= WorldLonSpan ? 0.0 : NormalizeLongitude((minLon + maxLon) / 2.0);
        return new RouteView(centerLat, centerLon, latSpan, lonSpan);
    }
}
