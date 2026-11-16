using NetworkDiagnostic.Core.Utils;
using NetworkDiagnostic.Network;
using Xunit;

namespace UnitTests;

public sealed class GeoProjectionTests
{
    private const double Tolerance = 1e-6;

    // ---- Project ----

    [Fact]
    public void Equator_and_prime_meridian_project_to_the_center()
    {
        var (x, y) = GeoProjection.Project(0, 0, 800, 600);
        Assert.Equal(400, x, Tolerance);
        Assert.Equal(300, y, Tolerance);
    }

    [Fact]
    public void Project_maps_edges_of_the_world()
    {
        var (westX, _) = GeoProjection.Project(0, -180, 800, 600);
        var (eastX, _) = GeoProjection.Project(0, 179.999999, 800, 600);
        var (_, northY) = GeoProjection.Project(85, 0, 800, 600);
        var (_, southY) = GeoProjection.Project(-85, 0, 800, 600);
        Assert.Equal(0, westX, Tolerance);
        Assert.Equal(800, eastX, 3);
        Assert.Equal(0, northY, Tolerance);
        Assert.Equal(600, southY, Tolerance);
    }

    [Fact]
    public void Poles_are_clamped_to_plus_minus_85()
    {
        var (_, atPole) = GeoProjection.Project(90, 0, 800, 600);
        var (_, atLimit) = GeoProjection.Project(85, 0, 800, 600);
        var (_, atSouthPole) = GeoProjection.Project(-90, 0, 800, 600);
        var (_, atSouthLimit) = GeoProjection.Project(-85, 0, 800, 600);
        Assert.Equal(atLimit, atPole, Tolerance);
        Assert.Equal(atSouthLimit, atSouthPole, Tolerance);
        Assert.Equal(85.0, GeoProjection.ClampLatitude(120));
        Assert.Equal(-85.0, GeoProjection.ClampLatitude(-120));
    }

    [Fact]
    public void Longitudes_wrap_around_the_antimeridian()
    {
        var (wrappedX, _) = GeoProjection.Project(0, 190, 800, 600);
        var (plainX, _) = GeoProjection.Project(0, -170, 800, 600);
        Assert.Equal(plainX, wrappedX, Tolerance);
        Assert.Equal(-170.0, GeoProjection.NormalizeLongitude(190), Tolerance);
        Assert.Equal(170.0, GeoProjection.NormalizeLongitude(-190), Tolerance);
        Assert.Equal(-180.0, GeoProjection.NormalizeLongitude(540), Tolerance);
        Assert.Equal(-180.0, GeoProjection.NormalizeLongitude(180), Tolerance);
    }

    [Fact]
    public void Northern_latitudes_project_above_southern_ones()
    {
        var (_, northY) = GeoProjection.Project(40, 10, 800, 600);
        var (_, southY) = GeoProjection.Project(-40, 10, 800, 600);
        Assert.True(northY < 300 && southY > 300);
    }

    // ---- FrameRoute ----

    [Fact]
    public void Framing_an_empty_route_shows_the_whole_world()
    {
        var view = GeoProjection.FrameRoute([]);
        Assert.Equal(0, view.CenterLat, Tolerance);
        Assert.Equal(0, view.CenterLon, Tolerance);
        Assert.Equal(GeoProjection.WorldLatSpan, view.LatSpan, Tolerance);
        Assert.Equal(GeoProjection.WorldLonSpan, view.LonSpan, Tolerance);
    }

    [Fact]
    public void Framing_a_single_point_centers_on_it_with_the_minimum_span()
    {
        var view = GeoProjection.FrameRoute([(35.7, 51.4)]);
        Assert.Equal(35.7, view.CenterLat, Tolerance);
        Assert.Equal(51.4, view.CenterLon, Tolerance);
        Assert.Equal(5.0, view.LatSpan, Tolerance);
        Assert.Equal(5.0, view.LonSpan, Tolerance);
    }

    [Fact]
    public void Framing_a_spread_route_centers_on_the_bbox_and_pads_the_span()
    {
        // Raw bbox: lat 0..10, lon 0..20; default padding 0.2 grows the span by 1.4x.
        var view = GeoProjection.FrameRoute([(0, 0), (10, 20)]);
        Assert.Equal(5, view.CenterLat, Tolerance);
        Assert.Equal(10, view.CenterLon, Tolerance);
        Assert.Equal(14, view.LatSpan, Tolerance);
        Assert.Equal(28, view.LonSpan, Tolerance);
    }

    [Fact]
    public void Framing_with_zero_padding_keeps_the_raw_span()
    {
        var view = GeoProjection.FrameRoute([(0, 0), (10, 20)], paddingFraction: 0);
        Assert.Equal(10, view.LatSpan, Tolerance);
        Assert.Equal(20, view.LonSpan, Tolerance);
    }

    [Fact]
    public void Framing_never_exceeds_the_world()
    {
        var view = GeoProjection.FrameRoute([(-80, -170), (80, 170)]);
        Assert.True(view.LatSpan <= GeoProjection.WorldLatSpan);
        Assert.True(view.LonSpan <= GeoProjection.WorldLonSpan);
    }

    [Fact]
    public void Framed_route_points_project_inside_the_canvas()
    {
        (double Lat, double Lon)[] route = [(35.7, 51.4), (41.0, 28.9), (48.8, 2.3), (51.5, -0.12)];
        var view = GeoProjection.FrameRoute(route);
        foreach (var (lat, lon) in route)
        {
            var (x, y) = GeoProjection.ProjectInView(lat, lon, view, 800, 600);
            Assert.InRange(x, 0, 800);
            Assert.InRange(y, 0, 600);
        }
    }

    [Fact]
    public void Project_in_view_places_the_view_center_at_the_canvas_center()
    {
        var view = new RouteView(20, 30, 40, 80);
        var (x, y) = GeoProjection.ProjectInView(20, 30, view, 800, 600);
        Assert.Equal(400, x, Tolerance);
        Assert.Equal(300, y, Tolerance);
    }

    // ---- GeoIpService.IsPublicIp ----

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("172.32.0.1")]   // just outside 172.16.0.0/12
    [InlineData("100.128.0.1")]  // just outside 100.64.0.0/10
    [InlineData("2001:4860:4860::8888")]
    public void Public_addresses_are_public(string ip) => Assert.True(GeoIpService.IsPublicIp(ip));

    [Theory]
    [InlineData("192.168.1.1")]      // RFC 1918
    [InlineData("10.0.0.5")]         // RFC 1918
    [InlineData("172.16.0.1")]       // RFC 1918
    [InlineData("172.31.255.255")]   // RFC 1918, top of the range
    [InlineData("127.0.0.1")]        // loopback
    [InlineData("100.64.0.1")]       // CGNAT
    [InlineData("100.127.255.255")]  // CGNAT, top of the range
    [InlineData("169.254.1.1")]      // link-local
    [InlineData("0.0.0.0")]          // unspecified
    [InlineData("224.0.0.1")]        // multicast
    [InlineData("::1")]              // IPv6 loopback
    [InlineData("fe80::1")]          // IPv6 link-local
    [InlineData("fd00::1")]          // IPv6 unique local
    [InlineData("not-an-ip")]
    [InlineData("")]
    [InlineData(null)]
    public void Non_public_addresses_are_not_public(string? ip) => Assert.False(GeoIpService.IsPublicIp(ip));

    // ---- GeoIpService.BuildUrl ----

    [Fact]
    public void Built_in_endpoint_is_used_without_a_template()
    {
        Assert.Equal("https://ipwho.is/8.8.8.8", GeoIpService.BuildUrl(null, "8.8.8.8"));
        Assert.Equal("https://ipwho.is/8.8.8.8", GeoIpService.BuildUrl("", "8.8.8.8"));
        Assert.Equal("https://ipwho.is/", GeoIpService.BuildUrl(null, ""));
    }

    [Fact]
    public void Endpoint_template_substitutes_the_escaped_ip()
    {
        Assert.Equal("https://geo.example.com/8.8.8.8",
            GeoIpService.BuildUrl("https://geo.example.com/{ip}", "8.8.8.8"));
        Assert.Equal("https://geo.example.com/lookup?ip=a%20b",
            GeoIpService.BuildUrl("https://geo.example.com/lookup?ip={ip}", "a b"));
    }
}
