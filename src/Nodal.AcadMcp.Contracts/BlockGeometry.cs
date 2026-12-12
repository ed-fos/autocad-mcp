namespace Nodal.AcadMcp.Contracts;

/// <summary>A polyline vertex: a point, and the bulge of the piece that leaves it (0 for a straight piece).</summary>
public readonly record struct OutlineVertex(double X, double Y, double Bulge = 0);

/// <summary>
/// The 2D arithmetic behind block authoring: turning an outline with arcs into the polygon a
/// wipeout needs, deciding whether a point is under a mask, and checking a view for mirror
/// symmetry. Kept free of AutoCAD so it can be tested.
/// </summary>
public static class BlockGeometry
{
    /// <summary>Most pieces one arc is cut into, however fine the tolerance.</summary>
    public const int MaxPiecesPerArc = 256;

    /// <summary>
    /// The closed outline as a polygon, each arc cut into chords that stay within
    /// <paramref name="tolerance"/> of it. A wipeout can only be a polygon, so this is the mask
    /// for an outline that has arcs. The first point is not repeated at the end. The pieces of an
    /// arc that bulges outward lie inside it, so the mask never reaches past such an edge.
    /// </summary>
    public static List<(double X, double Y)> Facet(IReadOnlyList<OutlineVertex> outline, double tolerance)
    {
        var polygon = new List<(double X, double Y)>();
        for (var i = 0; i < outline.Count; i++)
        {
            var from = outline[i];
            var to = outline[(i + 1) % outline.Count];
            Add(polygon, from.X, from.Y);
            if (Math.Abs(from.Bulge) < 1e-12) continue;

            double dx = to.X - from.X, dy = to.Y - from.Y, chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord < 1e-12) continue;

            var bulge = from.Bulge;
            var radius = chord * (1 + bulge * bulge) / (4 * Math.Abs(bulge));
            // The centre is off the middle of the chord, to its left for a counter-clockwise arc.
            var offset = chord / 2 * (1 - bulge * bulge) / (2 * bulge);
            double cx = (from.X + to.X) / 2 - dy / chord * offset, cy = (from.Y + to.Y) / 2 + dx / chord * offset;
            var sweep = 4 * Math.Atan(bulge);
            var start = Math.Atan2(from.Y - cy, from.X - cx);

            var pieces = Pieces(radius, Math.Abs(sweep), tolerance);
            for (var k = 1; k < pieces; k++)
            {
                var angle = start + sweep * k / pieces;
                Add(polygon, cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle));
            }
        }
        if (polygon.Count > 1 && Same(polygon[0], polygon[^1])) polygon.RemoveAt(polygon.Count - 1);
        return polygon;

        static void Add(List<(double X, double Y)> points, double x, double y)
        {
            if (points.Count == 0 || !Same(points[^1], (x, y))) points.Add((x, y));
        }
        static bool Same((double X, double Y) a, (double X, double Y) b) => Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9;
    }

    /// <summary>How many chords keep an arc of this radius and sweep within the tolerance.</summary>
    public static int Pieces(double radius, double sweep, double tolerance)
    {
        if (radius <= 0 || sweep <= 0) return 1;
        if (tolerance <= 0 || tolerance >= radius) return Math.Max(2, (int)Math.Ceiling(sweep / (Math.PI / 2)));
        var step = 2 * Math.Acos(1 - tolerance / radius);
        return (int)Math.Clamp(Math.Ceiling(sweep / step), 2, MaxPiecesPerArc);
    }

    /// <summary>
    /// The length two arc pieces of one circle have in common, 0 when they only meet end to end
    /// or lie apart. Each piece is the arc under half a turn between its two ends, which is how
    /// <see cref="Segment2"/> describes an arc. The pieces are taken to be on the same circle:
    /// the caller has compared their centres and radii.
    /// </summary>
    public static double ArcOverlap(Segment2 first, Segment2 second)
    {
        if (first.Radius <= 0 || second.Radius <= 0) return 0;
        var (startA, lengthA) = Span(first);
        var (startB, lengthB) = Span(second);

        var shared = 0.0;
        for (var turn = -1; turn <= 1; turn++)
        {
            var from = Math.Max(startA, startB + turn * 2 * Math.PI);
            var to = Math.Min(startA + lengthA, startB + lengthB + turn * 2 * Math.PI);
            if (to > from) shared += to - from;
        }
        return shared * first.Radius;

        // The piece as a start angle in [0, 2 pi) and a counter-clockwise length under pi.
        static (double Start, double Length) Span(Segment2 s)
        {
            var a = Math.Atan2(s.Y1 - s.Cy, s.X1 - s.Cx);
            var b = Math.Atan2(s.Y2 - s.Cy, s.X2 - s.Cx);
            var sweep = b - a;
            while (sweep > Math.PI) sweep -= 2 * Math.PI;
            while (sweep <= -Math.PI) sweep += 2 * Math.PI;
            var start = sweep >= 0 ? a : b;
            if (start < 0) start += 2 * Math.PI;
            return (start, Math.Abs(sweep));
        }
    }

    /// <summary>Whether the point is inside the polygon, or within <paramref name="tolerance"/> of its edge.</summary>
    public static bool Covers(IReadOnlyList<(double X, double Y)> polygon, double x, double y, double tolerance)
    {
        if (polygon.Count < 3) return false;
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i]; var b = polygon[j];
            if (DraftingChecks.SegmentDistance(new Segment2(0, a.X, a.Y, b.X, b.Y), x, y) <= tolerance) return true;
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>The polygon's area, positive whichever way round it runs.</summary>
    public static double Area(IReadOnlyList<(double X, double Y)> polygon)
    {
        double twice = 0;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            twice += polygon[j].X * polygon[i].Y - polygon[i].X * polygon[j].Y;
        return Math.Abs(twice) / 2;
    }

    /// <summary>
    /// How many of the points have no mirror image, left to right about the line X =
    /// <paramref name="axisX"/>, among the others. 0 means the view is symmetric about that line,
    /// which a plan or front view drawn from a centreline should be.
    /// </summary>
    public static int Unmirrored(IReadOnlyList<(double X, double Y)> points, double axisX, double tolerance)
    {
        var step = Math.Max(tolerance, 1e-12) * 2;
        var cells = new HashSet<(long, long)>();
        foreach (var p in points) cells.Add(((long)Math.Round(p.X / step), (long)Math.Round(p.Y / step)));

        var unmatched = 0;
        foreach (var p in points)
        {
            long mx = (long)Math.Round((2 * axisX - p.X) / step), my = (long)Math.Round(p.Y / step);
            var found = false;
            for (var dx = -1L; dx <= 1 && !found; dx++)
                for (var dy = -1L; dy <= 1 && !found; dy++)
                    found = cells.Contains((mx + dx, my + dy));
            if (!found) unmatched++;
        }
        return unmatched;
    }
}
