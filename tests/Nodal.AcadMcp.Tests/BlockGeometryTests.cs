using Nodal.AcadMcp.Contracts;
using Xunit;

namespace Nodal.AcadMcp.Tests;

/// <summary>
/// The arithmetic behind block authoring. A mask that reaches past its outline hides a
/// neighbour's linework, and one cut too coarsely shows as a faceted edge, so the faceting is
/// pinned here.
/// </summary>
public class BlockGeometryTests
{
    private static readonly double QuarterBulge = Math.Tan(Math.PI / 8);   // a 90 degree arc

    private static Segment2 ArcPiece(double fromDegrees, double toDegrees, double radius = 10, double cx = 0, double cy = 0)
    {
        double a = fromDegrees * Math.PI / 180, b = toDegrees * Math.PI / 180;
        return new Segment2(0, cx + radius * Math.Cos(a), cy + radius * Math.Sin(a), cx + radius * Math.Cos(b), cy + radius * Math.Sin(b), cx, cy, radius);
    }

    [Fact]
    public void Arcs_that_share_part_of_a_circle_overlap_by_the_shared_length()
    {
        // 0 to 80 degrees and 50 to 130 degrees share 30 degrees, whichever way each was drawn.
        var expected = 10 * 30 * Math.PI / 180;

        Assert.Equal(expected, BlockGeometry.ArcOverlap(ArcPiece(0, 80), ArcPiece(50, 130)), 9);
        Assert.Equal(expected, BlockGeometry.ArcOverlap(ArcPiece(80, 0), ArcPiece(50, 130)), 9);
        Assert.Equal(expected, BlockGeometry.ArcOverlap(ArcPiece(0, 80), ArcPiece(130, 50)), 9);
    }

    [Fact]
    public void Arcs_that_meet_end_to_end_or_lie_apart_do_not_overlap()
    {
        Assert.Equal(0, BlockGeometry.ArcOverlap(ArcPiece(0, 90), ArcPiece(90, 180)), 9);
        Assert.Equal(0, BlockGeometry.ArcOverlap(ArcPiece(0, 40), ArcPiece(200, 260)), 9);
    }

    [Fact]
    public void An_arc_drawn_twice_overlaps_along_its_whole_length()
    {
        Assert.Equal(10 * Math.PI / 2, BlockGeometry.ArcOverlap(ArcPiece(90, 180), ArcPiece(180, 90)), 9);
    }

    [Fact]
    public void Arc_overlap_is_found_across_the_point_where_the_angle_wraps()
    {
        // 150 to 210 degrees and 170 to 250 degrees both cross 180, where atan2 jumps sign.
        Assert.Equal(10 * 40 * Math.PI / 180, BlockGeometry.ArcOverlap(ArcPiece(150, 210), ArcPiece(170, 250)), 9);
        // 330 to 20 degrees and 350 to 60 degrees both cross 0.
        Assert.Equal(10 * 30 * Math.PI / 180, BlockGeometry.ArcOverlap(ArcPiece(330, 380), ArcPiece(350, 420)), 9);
    }

    [Fact]
    public void A_straight_sided_outline_facets_to_its_own_corners()
    {
        var square = new[] { new OutlineVertex(0, 0), new OutlineVertex(10, 0), new OutlineVertex(10, 10), new OutlineVertex(0, 10) };

        var polygon = BlockGeometry.Facet(square, 0.01);

        Assert.Equal(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0), (0.0, 10.0) }, polygon);
    }

    [Fact]
    public void An_arc_is_cut_into_chords_that_stay_within_the_tolerance()
    {
        // A square with one corner rounded: a quarter circle of radius 5 about (5, 5).
        var outline = new[] { new OutlineVertex(5, 0, QuarterBulge), new OutlineVertex(10, 5), new OutlineVertex(10, 10), new OutlineVertex(0, 10), new OutlineVertex(0, 0) };

        var polygon = BlockGeometry.Facet(outline, 0.01);

        var onArc = polygon.Where(p => p.X is > 5 and < 10 && p.Y is > 0 and < 5).ToList();
        Assert.NotEmpty(onArc);
        Assert.All(onArc, p => Assert.Equal(5, Math.Sqrt((p.X - 5) * (p.X - 5) + (p.Y - 5) * (p.Y - 5)), 9));
        // The middle of each chord is the furthest the mask gets from the arc.
        var arcPoints = new[] { (5.0, 0.0) }.Concat(onArc).Append((10.0, 5.0)).ToList();
        for (var i = 1; i < arcPoints.Count; i++)
        {
            double mx = (arcPoints[i - 1].Item1 + arcPoints[i].Item1) / 2, my = (arcPoints[i - 1].Item2 + arcPoints[i].Item2) / 2;
            Assert.InRange(5 - Math.Sqrt((mx - 5) * (mx - 5) + (my - 5) * (my - 5)), 0, 0.01);
        }
    }

    [Fact]
    public void A_clockwise_arc_bulges_the_other_way()
    {
        // Left to right with a negative bulge: the arc rises above the chord instead of dipping below it.
        var outline = new[] { new OutlineVertex(0, 0, -QuarterBulge), new OutlineVertex(10, 0), new OutlineVertex(5, 20) };

        var polygon = BlockGeometry.Facet(outline, 0.01);

        Assert.Contains(polygon, p => p.Y > 0.5 && p.X is > 0 and < 10 && p.Y < 3);
        Assert.DoesNotContain(polygon, p => p.Y < -1e-9);
    }

    [Fact]
    public void A_full_circle_drawn_as_two_half_arcs_facets_all_the_way_round()
    {
        var circle = new[] { new OutlineVertex(-5, 0, 1), new OutlineVertex(5, 0, 1) };

        var polygon = BlockGeometry.Facet(circle, 0.001);

        Assert.True(polygon.Count >= 32);
        Assert.All(polygon, p => Assert.Equal(5, Math.Sqrt(p.X * p.X + p.Y * p.Y), 9));
        Assert.Equal(Math.PI * 25, BlockGeometry.Area(polygon), 0);
    }

    [Theory]
    [InlineData(200, Math.PI / 2, 0.01, 79)]
    [InlineData(1, Math.PI, 0.01, 12)]
    [InlineData(1, Math.PI, 5, 2)]          // tolerance larger than the radius: one piece per quarter turn
    [InlineData(1e6, Math.PI, 1e-9, BlockGeometry.MaxPiecesPerArc)]
    public void The_number_of_pieces_follows_the_tolerance_and_is_bounded(double radius, double sweep, double tolerance, int expected)
    {
        Assert.Equal(expected, BlockGeometry.Pieces(radius, sweep, tolerance));
    }

    [Fact]
    public void A_mask_covers_its_inside_and_its_edge_and_nothing_else()
    {
        var polygon = new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0), (0.0, 10.0) };

        Assert.True(BlockGeometry.Covers(polygon, 5, 5, 1e-6));
        Assert.True(BlockGeometry.Covers(polygon, 10, 4, 1e-6));        // on the edge
        Assert.True(BlockGeometry.Covers(polygon, 10.0000005, 4, 1e-6)); // within tolerance of it
        Assert.False(BlockGeometry.Covers(polygon, 10.5, 4, 1e-6));
        Assert.False(BlockGeometry.Covers(polygon, -1, -1, 1e-6));
    }

    [Fact]
    public void A_view_drawn_about_its_centreline_has_no_unmirrored_points()
    {
        var symmetric = new[] { (-5.0, 0.0), (5.0, 0.0), (-3.0, 8.0), (3.0, 8.0), (0.0, 12.0) };
        var lopsided = symmetric.Append((4.0, 2.0)).ToArray();

        Assert.Equal(0, BlockGeometry.Unmirrored(symmetric, 0, 1e-6));
        Assert.Equal(1, BlockGeometry.Unmirrored(lopsided, 0, 1e-6));
        Assert.Equal(0, BlockGeometry.Unmirrored(symmetric.Select(p => (p.Item1 + 100, p.Item2)).ToArray(), 100, 1e-6));
    }
}
