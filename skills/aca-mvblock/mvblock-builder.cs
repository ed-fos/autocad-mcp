// Nodal AcadMcp - multi-view block builder. Pass this whole file as run_csharp's 'prelude'.
// Requires AutoCAD Architecture. Everything below is a local function or local variable, so the
// snippet ('code') can call it directly. See SKILL.md for the conventions this file implements.
//
// THE BLOCK FRAME. Build every part in the block's own frame, 1:1, in drawing units:
//   * origin = insertion point; +Z up; Z = 0 is the floor (mounted items keep their height in Z);
//   * the object's FRONT faces -Y (ACA's Front view looks from -Y toward +Y);
//   * against-wall objects: origin at the midpoint of the back edge, the object in Y <= 0;
//     free-standing objects: origin at the centre of the footprint.
// Parts stay non-database-resident until MvbBuild appends them.
// TEMPORARIES: every object this file makes that does not end up in the drawing is disposed before
// it returns, or handed to the bridge's Own(...) (Nodal AcadMcp 0.3.3 or later), which disposes it
// when the call ends unless it went into the drawing. An undisposed one is deleted later on the
// garbage collector's thread, and that has crashed AutoCAD. Snippets follow the same rule.

var MvbParts = new List<(Solid3d Solid, string Material)>();
// Own: a part left over when MvbBuild throws (a name already taken, say) is disposed at the end of the call.
void MvbAdd(Solid3d solid, string material = null) => MvbParts.Add((Own(solid), material));
// Dispose anything disposable (Brep edges, Ge curves) and ignore everything else.
void MvbFree(object o) { if (o is IDisposable d) d.Dispose(); }

Matrix3d MvbAlign(Point3d origin, Vector3d xAxis, Vector3d yAxis)
{
    var x = xAxis.GetNormal(); var y = yAxis.GetNormal(); var z = x.CrossProduct(y).GetNormal(); y = z.CrossProduct(x);
    return Matrix3d.AlignCoordinateSystem(Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis, origin, x, y, z);
}
Matrix3d MvbAxisFrame(Point3d origin, Vector3d axis)
{
    var z = axis.GetNormal(); var x = z.GetPerpendicularVector().GetNormal();
    return Matrix3d.AlignCoordinateSystem(Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis, origin, x, z.CrossProduct(x), z);
}

// ---------------------------------------------------------------- primitives (block frame)

Solid3d MvbBox(double x0, double y0, double z0, double x1, double y1, double z1)
{
    var s = new Solid3d(); s.CreateBox(Math.Abs(x1 - x0), Math.Abs(y1 - y0), Math.Abs(z1 - z0));
    s.TransformBy(Matrix3d.Displacement(new Vector3d((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2))); return s;
}
// Cylinder (or cone frustum with topRadius) standing on baseCentre along axis.
Solid3d MvbCylinder(Point3d baseCentre, Vector3d axis, double radius, double length, double topRadius = -1)
{
    var s = new Solid3d(); s.CreateFrustum(length, radius, radius, topRadius < 0 ? radius : topRadius);
    s.TransformBy(MvbAxisFrame(baseCentre + axis.GetNormal() * (length / 2), axis)); return s;
}
Solid3d MvbSphere(Point3d centre, double radius) { var s = new Solid3d(); s.CreateSphere(radius); s.TransformBy(Matrix3d.Displacement(centre.GetAsVector())); return s; }
Solid3d MvbTorus(Point3d centre, Vector3d axis, double majorRadius, double minorRadius)
{ var s = new Solid3d(); s.CreateTorus(majorRadius, minorRadius); s.TransformBy(MvbAxisFrame(centre, axis)); return s; }

// A planar profile: points with optional bulges (bulge i belongs to the segment leaving point i).
Polyline MvbProfile(IList<Point2d> pts, IList<double> bulges = null, bool closed = true)
{
    var pl = new Polyline();
    for (int i = 0; i < pts.Count; i++) pl.AddVertexAt(i, pts[i], bulges != null && i < bulges.Count ? bulges[i] : 0, 0, 0);
    pl.Closed = closed; return pl;
}
// Round the corners of an open or closed point path (for bent tubes and soft plan outlines).
(List<Point2d> Pts, List<double> Bulges) MvbRoundCorners(IList<Point2d> pts, double radius, bool closed = false)
{
    var outP = new List<Point2d>(); var outB = new List<double>(); int n = pts.Count;
    for (int i = 0; i < n; i++)
    {
        bool corner = closed || (i > 0 && i < n - 1);
        if (!corner || radius <= 0) { outP.Add(pts[i]); outB.Add(0); continue; }
        var a = pts[(i - 1 + n) % n]; var p = pts[i]; var b = pts[(i + 1) % n];
        var u1 = (a - p).GetNormal(); var u2 = (b - p).GetNormal();
        double theta = u1.GetAngleTo(u2); if (theta < 1e-6 || Math.PI - theta < 1e-6) { outP.Add(p); outB.Add(0); continue; }
        double d = radius / Math.Tan(theta / 2);
        double turn = (p - a).X * (b - p).Y - (p - a).Y * (b - p).X;
        outP.Add(p + u1 * d); outB.Add(Math.Sign(turn) * Math.Tan((Math.PI - theta) / 4));
        outP.Add(p + u2 * d); outB.Add(0);
    }
    return (outP, outB);
}
Region MvbRegion(Curve closedCurve)
{
    // Disposing a DBObjectCollection leaves its members alone, so the region returned survives it.
    using var input = new DBObjectCollection { closedCurve };
    using var regions = Region.CreateFromCurves(input);
    if (regions.Count == 0) throw new InvalidOperationException("Profile is not a closed, non-self-intersecting loop.");
    for (int i = 1; i < regions.Count; i++) regions[i].Dispose();
    return (Region)regions[0];
}
// Extrude a profile drawn in its own XY. The profile's X maps to xAxis, Y to yAxis, and it is
// extruded 'depth' along xAxis x yAxis, starting at 'origin'.
Solid3d MvbExtrude(Polyline profile, double depth, Point3d origin, Vector3d xAxis, Vector3d yAxis)
{
    using var region = MvbRegion(profile);
    using var options = new SweepOptions();
    var s = new Solid3d(); s.CreateExtrudedSolid(region, new Vector3d(0, 0, depth), options);
    s.TransformBy(MvbAlign(origin, xAxis, yAxis)); profile.Dispose(); return s;
}
// A plan outline (block X,Y) extruded vertically from z0 to z1.
Solid3d MvbExtrudePlan(IList<Point2d> pts, double z0, double z1, IList<double> bulges = null)
    => MvbExtrude(MvbProfile(pts, bulges), z1 - z0, new Point3d(0, 0, z0), Vector3d.XAxis, Vector3d.YAxis);
// An elevation outline (X across, Z up, as seen in the Front view) extruded from y0 toward +Y by depth.
Solid3d MvbExtrudeFront(IList<Point2d> xz, double y0, double depth, IList<double> bulges = null)
    => MvbExtrude(MvbProfile(xz, bulges), -depth, new Point3d(0, y0, 0), Vector3d.XAxis, Vector3d.ZAxis);
// A side outline (Y across, Z up) extruded from x0 toward +X by width.
Solid3d MvbExtrudeSide(IList<Point2d> yz, double x0, double width, IList<double> bulges = null)
    => MvbExtrude(MvbProfile(yz, bulges), width, new Point3d(x0, 0, 0), Vector3d.YAxis, Vector3d.ZAxis);
// A plan rectangle with rounded vertical corners, extruded from z0 to z1.
Solid3d MvbRoundedBox(double x0, double y0, double x1, double y1, double z0, double z1, double cornerRadius)
{
    var r = MvbRoundCorners(new[] { new Point2d(x0, y0), new Point2d(x1, y0), new Point2d(x1, y1), new Point2d(x0, y1) }, cornerRadius, true);
    return MvbExtrudePlan(r.Pts, z0, z1, r.Bulges);
}
// Lathe: profile points are (radius, height) pairs, revolved a full turn about 'axis' through axisBase.
Solid3d MvbRevolve(IList<Point2d> radiusHeight, Point3d axisBase, Vector3d axis, IList<double> bulges = null)
{
    using var profile = MvbProfile(radiusHeight, bulges);
    using var region = MvbRegion(profile);
    using var options = new RevolveOptions();
    var s = new Solid3d(); s.CreateRevolvedSolid(region, Point3d.Origin, Vector3d.YAxis, 2 * Math.PI, 0, options);
    var a = axis.GetNormal(); var u = a.GetPerpendicularVector().GetNormal();
    s.TransformBy(Matrix3d.AlignCoordinateSystem(Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis, axisBase, u, a, u.CrossProduct(a)));
    return s;
}
// A path in a plane (for tubes): pts/bulges in the plane's XY, mapped by origin/xAxis/yAxis.
Polyline MvbPlanePath(IList<Point2d> pts, IList<double> bulges, Point3d origin, Vector3d xAxis, Vector3d yAxis)
{ var pl = MvbProfile(pts, bulges, false); pl.TransformBy(MvbAlign(origin, xAxis, yAxis)); return pl; }
// A round tube (or rod) swept along any curve. Rounded paths sweep cleanly; sharp corners may fail.
Solid3d MvbTube(Curve path, double radius, double wall = 0)
{
    var b = new SweepOptionsBuilder { Align = SweepOptionsAlignOption.AlignSweepEntityToPath, BasePoint = Point3d.Origin, Bank = false };
    Solid3d Sweep(double r) { using var c = new Circle(Point3d.Origin, Vector3d.ZAxis, r); using var o = b.ToSweepOptions(); var s = new Solid3d(); s.CreateSweptSolid(c, path, o); return s; }
    var outer = Sweep(radius);
    if (wall > 0 && wall < radius) { var inner = Sweep(radius - wall); outer.BooleanOperation(BooleanOperationType.BoolSubtract, inner); inner.Dispose(); }
    path.Dispose(); return outer;
}
// Cut away everything below z (default the floor). Run legs, posts and splayed tubes past the
// floor, then cut them flat, so the object stands on Z = 0 instead of on a tube's end cap.
Solid3d MvbCutBelow(Solid3d s, double z = 0)
{
    var e = s.GeometricExtents; double pad = (e.MaxPoint - e.MinPoint).Length + 1;
    if (e.MinPoint.Z >= z) return s;
    return MvbSubtract(s, MvbBox(e.MinPoint.X - pad, e.MinPoint.Y - pad, e.MinPoint.Z - pad, e.MaxPoint.X + pad, e.MaxPoint.Y + pad, z));
}
Solid3d MvbUnite(Solid3d a, params Solid3d[] others) { foreach (var o in others) { a.BooleanOperation(BooleanOperationType.BoolUnite, o); o.Dispose(); } return a; }
Solid3d MvbSubtract(Solid3d a, params Solid3d[] tools) { foreach (var t in tools) { a.BooleanOperation(BooleanOperationType.BoolSubtract, t); t.Dispose(); } return a; }
// Round every edge (cushions, soft corners) and RETURN the rounded solid (use the return value).
// Keep radius below half the thinnest dimension. Smooth (tangent) edges, such as those of
// MvbRoundCorners/MvbRoundedBox outlines or a line running into an arc, cannot be rounded: they are
// skipped and the report says how many edges stayed sharp.
var MvbNotes = new List<string>();
Solid3d MvbFilletAll(Solid3d s, double radius)
{
    var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "acdbmgdbrep") ?? System.Reflection.Assembly.Load("acdbmgdbrep");
    var brepT = asm.GetType("Autodesk.AutoCAD.BoundaryRepresentation.Brep");
    int n = 0; var brep = (IDisposable)Activator.CreateInstance(brepT, new object[] { s });
    try { foreach (var e in (System.Collections.IEnumerable)brepT.GetProperty("Edges").GetValue(brep)) { n++; MvbFree(e); } } finally { brep.Dispose(); }
    bool Round(Solid3d target, IList<SubentityId> edges)
    {
        var r = new DoubleCollection(); var z = new DoubleCollection(); foreach (var _ in edges) { r.Add(radius); z.Add(0); }
        try { target.FilletEdges(edges.ToArray(), r, z, z); return true; } catch { return false; }
    }
    var all = Enumerable.Range(1, n).Select(i => new SubentityId(SubentityType.Edge, (IntPtr)i)).ToList();
    var trial = (Solid3d)s.Clone();
    if (Round(trial, all)) { s.Dispose(); return trial; }
    trial.Dispose();
    var creases = MvbCreases(s);
    trial = (Solid3d)s.Clone();
    if (creases.Count > 0 && Round(trial, creases)) { MvbNotes.Add($"MvbFilletAll r={radius}: rounded {creases.Count} creases; {n - creases.Count} smooth (tangent) edges left as they are."); s.Dispose(); return trial; }
    trial.Dispose(); MvbNotes.Add($"MvbFilletAll r={radius}: the edges could not be rounded (radius too large?); the part is unchanged."); return s;
}
// The edges of a solid that are creases, not smooth (tangent) seams. Measured in a side database
// (a Brep edge's subentity path needs a resident solid): a small circle around each edge's midpoint
// is half inside the solid when the edge is smooth, and clearly more or less when it is a crease.
List<SubentityId> MvbCreases(Solid3d s)
{
    var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "acdbmgdbrep") ?? System.Reflection.Assembly.Load("acdbmgdbrep");
    var brepT = asm.GetType("Autodesk.AutoCAD.BoundaryRepresentation.Brep"); var edgeT = asm.GetType("Autodesk.AutoCAD.BoundaryRepresentation.Edge");
    var contain = brepT.GetMethods().First(m => m.Name == "GetPointContainment" && m.GetParameters().Length == 2);
    var result = new List<SubentityId>();
    var ext = s.GeometricExtents; double eps = Math.Max(1e-4, (ext.MaxPoint - ext.MinPoint).Length * 2e-4);
    using var sdb = new Database(true, true);
    ObjectId cid;
    using (var st = sdb.TransactionManager.StartTransaction())
    {
        var ms = (BlockTableRecord)st.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(sdb), OpenMode.ForWrite);
        var c = (Solid3d)s.Clone(); c.SetDatabaseDefaults(sdb); ms.AppendEntity(c); st.AddNewlyCreatedDBObject(c, true); cid = c.ObjectId;
        st.Commit();
    }
    // Built from a path (not the entity) so each edge can report its own subentity path.
    var brep = (IDisposable)Activator.CreateInstance(brepT, new object[] { new FullSubentityPath(new[] { cid }, new SubentityId(SubentityType.Null, IntPtr.Zero)) });
    try
    {
        // Each edge and its curve are disposed here, while the side database they point into still exists.
        foreach (var e in (System.Collections.IEnumerable)brepT.GetProperty("Edges").GetValue(brep))
        try
        {
            var id = ((FullSubentityPath)edgeT.GetProperty("SubentityPath").GetValue(e)).SubentId;
            using var crv = (Curve3d)edgeT.GetProperty("Curve").GetValue(e); using var iv = crv.GetInterval();
            double t = (iv.LowerBound + iv.UpperBound) / 2, dt = (iv.UpperBound - iv.LowerBound) * 1e-3;
            var p = crv.EvaluatePoint(t); var tan = (crv.EvaluatePoint(t + dt) - crv.EvaluatePoint(t - dt)).GetNormal();
            var u = tan.GetPerpendicularVector().GetNormal(); var v = tan.CrossProduct(u);
            int inside = 0; const int samples = 16;
            for (int k = 0; k < samples; k++)
            {
                // GetPointContainment(Point3d, out PointContainment) returns the containing entity; the answer is the out argument.
                var a = 2 * Math.PI * (k + 0.5) / samples; var args = new object[] { p + (u * Math.Cos(a) + v * Math.Sin(a)) * eps, null };
                contain.Invoke(brep, args); if (Convert.ToString(args[1]) == "Inside") inside++;
            }
            if (Math.Abs(inside - samples / 2) > 1) result.Add(id);
        }
        finally { MvbFree(e); }
    }
    finally { brep.Dispose(); }
    return result;
}
// Place parts yourself when no primitive fits: these transform in place and return the same solid.
Solid3d MvbMove(Solid3d s, double dx, double dy, double dz) { s.TransformBy(Matrix3d.Displacement(new Vector3d(dx, dy, dz))); return s; }
Solid3d MvbRotate(Solid3d s, double degrees, Point3d basePoint, Vector3d axis) { s.TransformBy(Matrix3d.Rotation(degrees * Math.PI / 180, axis, basePoint)); return s; }
// A mirrored COPY across the block's X = 0 plane (the left arm from the right arm).
Solid3d MvbMirrorX(Solid3d s) { using var plane = new Plane(Point3d.Origin, Vector3d.XAxis); var c = (Solid3d)s.Clone(); c.TransformBy(Matrix3d.Mirroring(plane)); return c; }

// ---------------------------------------------------------------- drawing setup

// What to know before building: units, the layer standard, and the MV definitions already present.
string MvbInfo()
{
    string standard = "?";
    try { standard = ((Autodesk.Aec.ApplicationServices.DrawingSetupVariables)tr.GetObject(Autodesk.Aec.ApplicationServices.DrawingSetupVariables.GetInstance(db, false), OpenMode.ForRead)).LayerStandard; } catch { }
    var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
    var names = new List<string>();
    if (nod.Contains("AEC_MVBLOCK_DEFS")) foreach (DBDictionaryEntry e in (DBDictionary)tr.GetObject(nod.GetAt("AEC_MVBLOCK_DEFS"), OpenMode.ForRead)) names.Add(e.Key);
    return $"drawing: {doc.Name}\nINSUNITS: {db.Insunits}\nlayer standard: {standard}\nFURN layer: {MvbLayerForKey("FURN", create: false) ?? "(no FURN key)"}\nMV definitions ({names.Count}): {string.Join("; ", names)}";
}

ObjectId MvbEnsureLayer(string name, Autodesk.AutoCAD.Colors.Color color = null, string linetype = null, LineWeight weight = LineWeight.ByLineWeightDefault, bool plot = true)
{
    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
    if (lt.Has(name)) return lt[name];
    lt.UpgradeOpen(); var rec = new LayerTableRecord { Name = name, IsPlottable = plot, LineWeight = weight };
    if (color != null) rec.Color = color;
    if (linetype != null) { var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead); if (ltt.Has(linetype)) rec.LinetypeObjectId = ltt[linetype]; }
    var id = lt.Add(rec); tr.AddNewlyCreatedDBObject(rec, true); return id;
}
// The layer an ACA layer key (FURN, CASE, APPL, PFIX, LITE, EQPM, ...) maps to in this drawing's layer standard.
string MvbLayerForKey(string key, bool create = true)
{
    var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
    if (!nod.Contains("AEC_LAYERKEY_STYLES")) return null;
    var styles = (DBDictionary)tr.GetObject(nod.GetAt("AEC_LAYERKEY_STYLES"), OpenMode.ForRead);
    string standard = null;
    try { standard = ((Autodesk.Aec.ApplicationServices.DrawingSetupVariables)tr.GetObject(Autodesk.Aec.ApplicationServices.DrawingSetupVariables.GetInstance(db, false), OpenMode.ForRead)).LayerStandard; } catch { }
    foreach (DBDictionaryEntry e in styles)
    {
        if (standard != null && styles.Count > 1 && e.Key != standard) continue;
        var style = (Autodesk.Aec.DatabaseServices.LayerKeyStyle)tr.GetObject(e.Value, OpenMode.ForRead);
        Autodesk.Aec.DatabaseServices.LayerKeyDefinition k; try { k = style.KeyDefinitions[key]; } catch { continue; }
        if (k == null) continue;
        if (create) MvbEnsureLayer(k.LayerName, k.Color, k.Linetype, k.Lineweight, k.IsPlottable);
        return k.LayerName;
    }
    return null;
}
// A colour-only render material so the model block renders sensibly. An existing material of that
// name (a library material, say) is reused untouched unless update: true.
// The diffuse map's blend factor must be 0: at the default 1 an empty (Scene) map replaces the
// colour with the object's own colour, and the part renders in its layer colour.
string MvbMaterial(string name, byte r, byte g, byte b, bool update = false)
{
    var dict = (DBDictionary)tr.GetObject(db.MaterialDictionaryId, OpenMode.ForRead);
    if (dict.Contains(name) && !update) return name;
    var diffuse = new Autodesk.AutoCAD.GraphicsInterface.MaterialDiffuseComponent(
        new Autodesk.AutoCAD.GraphicsInterface.MaterialColor(Autodesk.AutoCAD.GraphicsInterface.Method.Override, 1.0, new EntityColor(r, g, b)),
        new Autodesk.AutoCAD.GraphicsInterface.MaterialMap(Autodesk.AutoCAD.GraphicsInterface.Source.Scene, null, 0.0, new Autodesk.AutoCAD.GraphicsInterface.Mapper()));
    Material mat;
    if (dict.Contains(name)) { mat = (Material)tr.GetObject(dict.GetAt(name), OpenMode.ForWrite); mat.Diffuse = diffuse; }
    else { mat = new Material { Name = name, Diffuse = diffuse }; dict.UpgradeOpen(); dict.SetAt(name, mat); tr.AddNewlyCreatedDBObject(mat, true); }
    // Ambient and specular default to Inherit, which takes the OBJECT colour (the layer's) and tints
    // every face with it; override them like ACA's library materials do.
    mat.Ambient = new Autodesk.AutoCAD.GraphicsInterface.MaterialColor(Autodesk.AutoCAD.GraphicsInterface.Method.Override, 1.0, new EntityColor(r, g, b));
    mat.Specular = new Autodesk.AutoCAD.GraphicsInterface.MaterialSpecularComponent(
        new Autodesk.AutoCAD.GraphicsInterface.MaterialColor(Autodesk.AutoCAD.GraphicsInterface.Method.Override, 1.0, new EntityColor(255, 255, 255)),
        new Autodesk.AutoCAD.GraphicsInterface.MaterialMap(Autodesk.AutoCAD.GraphicsInterface.Source.Scene, null, 0.0, new Autodesk.AutoCAD.GraphicsInterface.Mapper()), 0.2);
    mat.ChannelFlags = Autodesk.AutoCAD.GraphicsInterface.ChannelFlags.UseDiffuse;
    return name;
}

// ---------------------------------------------------------------- hidden-line views

// Visible-edge projections of the united parts, one per orthographic direction, already moved
// onto ACA's planes: Top/Bottom flat at Z=0, Front/Back in XZ at the front/back face, Left/Right
// in YZ at the side faces. Returned curves are fresh, non-resident and database-free, and handed
// to Own(...), so any MvbBuild does not append is disposed when the call ends.
Dictionary<string, List<Entity>> MvbProject(IList<Solid3d> solids)
{
    var result = new Dictionary<string, List<Entity>>();
    using var sdb = new Database(true, true);
    using var st = sdb.TransactionManager.StartTransaction();
    var ms = (BlockTableRecord)st.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(sdb), OpenMode.ForWrite);
    Solid3d union = null;
    foreach (var s in solids)
    {
        var c = (Solid3d)s.Clone(); c.SetDatabaseDefaults(sdb);
        if (union == null) { ms.AppendEntity(c); st.AddNewlyCreatedDBObject(c, true); union = c; }
        else { union.BooleanOperation(BooleanOperationType.BoolUnite, c); c.Dispose(); }
    }
    var ext = union.GeometricExtents; var lo = ext.MinPoint; var hi = ext.MaxPoint;
    double m = Math.Max(1.0, (hi - lo).Length * 0.25);
    var views = new (string Name, Point3d A, Point3d B, Vector3d Up, Vector3d Look, Vector3d Move)[]
    {
        ("Top",    new Point3d(lo.X - m, lo.Y - m, hi.Z + m), new Point3d(hi.X + m, lo.Y - m, hi.Z + m), Vector3d.YAxis, -Vector3d.ZAxis, new Vector3d(0, 0, -(hi.Z + m))),
        ("Bottom", new Point3d(lo.X - m, lo.Y - m, lo.Z - m), new Point3d(hi.X + m, lo.Y - m, lo.Z - m), Vector3d.YAxis,  Vector3d.ZAxis, new Vector3d(0, 0, -(lo.Z - m))),
        ("Front",  new Point3d(lo.X - m, lo.Y - m, lo.Z - m), new Point3d(hi.X + m, lo.Y - m, lo.Z - m), Vector3d.ZAxis,  Vector3d.YAxis, new Vector3d(0, m, 0)),
        ("Back",   new Point3d(lo.X - m, hi.Y + m, lo.Z - m), new Point3d(hi.X + m, hi.Y + m, lo.Z - m), Vector3d.ZAxis, -Vector3d.YAxis, new Vector3d(0, -m, 0)),
        ("Left",   new Point3d(lo.X - m, lo.Y - m, lo.Z - m), new Point3d(lo.X - m, hi.Y + m, lo.Z - m), Vector3d.ZAxis,  Vector3d.XAxis, new Vector3d(m, 0, 0)),
        ("Right",  new Point3d(hi.X + m, lo.Y - m, lo.Z - m), new Point3d(hi.X + m, hi.Y + m, lo.Z - m), Vector3d.ZAxis, -Vector3d.XAxis, new Vector3d(-m, 0, 0)),
    };
    foreach (var v in views)
    {
        var sec = new Section(new Point3dCollection { v.A, v.B }, v.Up);
        ms.AppendEntity(sec); st.AddNewlyCreatedDBObject(sec, true); sec.State = SectionState.Plane;
        if (sec.ViewingDirection.DotProduct(v.Look) < 0) { sec.SetVertex(0, v.B); sec.SetVertex(1, v.A); }
        var set = (SectionSettings)st.GetObject(sec.Settings, OpenMode.ForWrite);
        set.CurrentSectionType = SectionType.Section2d;
        set.SetVisibility(SectionType.Section2d, SectionGeometry.BackgroundGeometry, true);
        set.SetHiddenLine(SectionType.Section2d, SectionGeometry.BackgroundGeometry, false);
        set.SetVisibility(SectionType.Section2d, SectionGeometry.ForegroundGeometry, false);
        set.SetVisibility(SectionType.Section2d, SectionGeometry.CurveTangencyLines, false);
        sec.GenerateSectionGeometry(union, out Array a1, out Array a2, out Array bg, out Array fg, out Array ct);
        var list = new List<Entity>(); var seen = new HashSet<string>();
        var move = Matrix3d.Displacement(v.Move);
        if (bg != null) foreach (Entity e in bg)
        {
            if (e is Curve c && c.GetDistanceAtParameter(c.EndParam) - c.GetDistanceAtParameter(c.StartParam) > 1e-4)
            {
                Curve fresh; using (var ge = c.GetGeCurve()) fresh = Own(Curve.CreateFromGeCurve(ge)); fresh.TransformBy(move);
                string P(Point3d p) => $"{p.X:0.###}/{p.Y:0.###}/{p.Z:0.###}";
                var mid = fresh.GetPointAtDist((fresh.GetDistanceAtParameter(fresh.EndParam) - fresh.GetDistanceAtParameter(fresh.StartParam)) / 2);
                var key = fresh.GetType().Name + string.Join(",", new[] { P(fresh.StartPoint), P(fresh.EndPoint) }.OrderBy(s => s)) + "@" + P(mid);
                if (seen.Add(key)) list.Add(fresh); else fresh.Dispose();
            }
        }
        foreach (var arr in new[] { a1, a2, bg, fg, ct }) if (arr != null) foreach (Entity e in arr) e.Dispose();
        sec.Erase();
        result[v.Name] = list;
    }
    return result;
}
// Best effort: a single region of the view's outline, as shipped ACA content carries in each 2D
// view block (it hides what is behind the object in hidden and shaded styles). Null if the
// projected curves form no closed loop.
Region MvbOutline(List<Entity> curves)
{
    // Projected edges meet at T-junctions, so split every curve where it crosses another before
    // asking for closed loops; the union of all loop regions is the view's filled outline.
    var pieces = new DBObjectCollection(); DBObjectCollection regions = null; Region keep = null;
    try
    {
        var cs = curves.OfType<Curve>().ToList();
        for (int i = 0; i < cs.Count; i++)
        {
            using var hits = new Point3dCollection();
            for (int j = 0; j < cs.Count; j++) if (i != j) cs[i].IntersectWith(cs[j], Intersect.OnBothOperands, hits, IntPtr.Zero, IntPtr.Zero);
            var prms = new List<double>();
            foreach (Point3d p in hits)
                try { var t = cs[i].GetParameterAtPoint(cs[i].GetClosestPointTo(p, false)); if (t > cs[i].StartParam + 1e-9 && t < cs[i].EndParam - 1e-9) prms.Add(t); } catch { }
            if (prms.Count == 0) { pieces.Add((Curve)cs[i].Clone()); continue; }
            using var split = cs[i].GetSplitCurves(new DoubleCollection(prms.Distinct().OrderBy(t => t).ToArray()));
            foreach (DBObject o in split) pieces.Add(o);
        }
        regions = Region.CreateFromCurves(pieces); if (regions.Count == 0) return null;
        var r0 = (Region)regions[0];
        for (int i = 1; i < regions.Count; i++) { var ri = (Region)regions[i]; try { r0.BooleanOperation(BooleanOperationType.BoolUnite, ri); } catch { } ri.Dispose(); }
        if (r0.Area > 1e-6) keep = Own(r0);
        return keep;
    }
    catch { return null; }
    finally
    {
        foreach (DBObject o in pieces) o.Dispose();
        pieces.Dispose();
        if (regions != null) { foreach (DBObject o in regions) if (o != keep && !o.IsDisposed) o.Dispose(); regions.Dispose(); }
    }
}

// ---------------------------------------------------------------- definition

ObjectId MvbRep(string key)
{
    var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
    var reps = (DBDictionary)tr.GetObject(nod.GetAt("AEC_DISP_REPS"), OpenMode.ForRead);
    return reps.Contains(key) ? reps.GetAt(key) : ObjectId.Null;
}
Autodesk.Aec.DatabaseServices.MultiViewBlockDisplayRepresentationDefinition MvbRepDef(ObjectId repId, params (ObjectId Block, Autodesk.Aec.DatabaseServices.ViewDirection[] Dirs)[] views)
{
    var rep = new Autodesk.Aec.DatabaseServices.MultiViewBlockDisplayRepresentationDefinition { DisplayRepresentationId = repId };
    foreach (var (block, dirs) in views)
    {
        var vd = new Autodesk.Aec.DatabaseServices.MultiViewBlockViewDefinition { BlockId = block };
        foreach (var d in dirs) vd.SetViewOn(d, true);
        rep.ViewDefinitions.Add(vd);
    }
    return rep;
}
ObjectId MvbNewBlock(string name)
{
    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
    var b = new BlockTableRecord { Name = name, Origin = Point3d.Origin, Units = db.Insunits, Explodable = true, BlockScaling = BlockScaling.Any };
    var id = bt.Add(b); tr.AddNewlyCreatedDBObject(b, true); return id;
}
void MvbAppend(ObjectId blockId, Entity e, bool byBlock)
{
    e.SetDatabaseDefaults(db); e.Layer = "0";
    if (byBlock) { e.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByBlock, 0); e.Linetype = "ByBlock"; e.LineWeight = LineWeight.ByBlock; }
    else { e.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByLayer, 256); e.Linetype = "ByLayer"; e.LineWeight = LineWeight.ByLayer; }
    var b = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForWrite); b.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
}

// Builds <name>_Top/_Bottom/_Front/_Back/_Left/_Right (2D, hidden lines removed, ByBlock) and
// <name>_Model (the parts, ByLayer, with materials) on layer 0, then the MV definition:
//   General: Top, Bottom, Front, Back, Left, Right -> their 2D block; Other -> _Model
//   Model:   _Model on all seven directions
//   Reflected (only when ceilingMounted): _Bottom on Top and Bottom (the underside, as an RCP shows it),
//            elevations as General, Other -> _Model
// topSymbol replaces the projected _Top with your own plan symbol (block frame, Z = 0).
// insertAt places one reference on the layer key's layer (or 'layer').
string MvbBuild(string name, string description, string layerKey = "FURN", string layer = null,
    Point3d? insertAt = null, double rotationDegrees = 0, bool ceilingMounted = false,
    List<Entity> topSymbol = null, bool outlines = true, bool snapPoints = true)
{
    if (MvbParts.Count == 0) throw new InvalidOperationException("Add parts with MvbAdd first.");
    SymbolUtilityServices.ValidateSymbolName(name, false);
    var defs = new Autodesk.Aec.DatabaseServices.DictionaryMultiViewBlockDefinition(db);
    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
    string[] suffixes = { "_Top", "_Bottom", "_Front", "_Back", "_Left", "_Right", "_Model" };
    if (defs.Has(name, tr)) throw new InvalidOperationException($"MV block definition '{name}' already exists.");
    foreach (var s in suffixes) if (bt.Has(name + s)) throw new InvalidOperationException($"Block '{name + s}' already exists.");

    var report = new List<string>();
    var solids = MvbParts.Select(p => p.Solid).ToList();
    Extents3d ext = solids[0].GeometricExtents; foreach (var s in solids.Skip(1)) ext.AddExtents(s.GeometricExtents);
    var views = MvbProject(solids);
    if (topSymbol != null) { foreach (var e in views["Top"]) e.Dispose(); views["Top"] = topSymbol; }

    var ids = new Dictionary<string, ObjectId>();
    foreach (var v in new[] { "Top", "Bottom", "Front", "Back", "Left", "Right" })
    {
        var id = ids[v] = MvbNewBlock(name + "_" + v);
        var curves = views[v]; Region outline = outlines ? MvbOutline(curves) : null;
        if (outline != null) MvbAppend(id, outline, true);
        foreach (var e in curves) MvbAppend(id, e, true);
        report.Add($"{name}_{v}: {curves.Count} curves{(outline != null ? $" + outline region {outline.Area:0.##}" : "")}");
    }
    var model = ids["Model"] = MvbNewBlock(name + "_Model");
    foreach (var (solid, material) in MvbParts) { MvbAppend(model, solid, false); if (material != null) solid.Material = material; }
    if (snapPoints)
    {
        MvbEnsureLayer("Defpoints", plot: false);
        foreach (var p in new[] { new Point3d(ext.MinPoint.X, ext.MinPoint.Y, 0), new Point3d(ext.MaxPoint.X, ext.MinPoint.Y, 0), new Point3d(ext.MaxPoint.X, ext.MaxPoint.Y, 0), new Point3d(ext.MinPoint.X, ext.MaxPoint.Y, 0) })
        { var pt = new DBPoint(p); MvbAppend(model, pt, false); pt.Layer = "Defpoints"; }
    }
    report.Add($"{name}_Model: {MvbParts.Count} solids, extents ({ext.MinPoint.X:0.###}, {ext.MinPoint.Y:0.###}, {ext.MinPoint.Z:0.###}) to ({ext.MaxPoint.X:0.###}, {ext.MaxPoint.Y:0.###}, {ext.MaxPoint.Z:0.###})");
    if (Math.Abs(ext.MinPoint.Z) > 1e-3)
        report.Add(ceilingMounted ? $"note: mounted between Z = {ext.MinPoint.Z:0.###} and {ext.MaxPoint.Z:0.###} (reference stays at floor level)."
            : $"WARNING: the model's lowest point is Z = {ext.MinPoint.Z:0.###}. Floor-standing objects must touch Z = 0 (MvbCutBelow); only mounted items sit higher.");
    if (ext.MinPoint.X > 1e-3 || ext.MaxPoint.X < -1e-3 || ext.MinPoint.Y > 1e-3 || ext.MaxPoint.Y < -1e-3) report.Add("WARNING: the insertion point (origin) lies outside the footprint; check the block frame.");

    var def = new Autodesk.Aec.DatabaseServices.MultiViewBlockDefinition();
    def.SetToStandard(db); def.SubSetDatabaseDefaults(db);
    defs.AddNewRecord(name, def); tr.AddNewlyCreatedDBObject(def, true);
    def.Description = description ?? "";
    var D = typeof(Autodesk.Aec.DatabaseServices.ViewDirection);
    Autodesk.Aec.DatabaseServices.ViewDirection Dir(string n) => (Autodesk.Aec.DatabaseServices.ViewDirection)Enum.Parse(D, n);
    var all = ((Autodesk.Aec.DatabaseServices.ViewDirection[])Enum.GetValues(D));
    var general = MvbRep("AecDbDispRepMvBlockRef"); var modelRep = MvbRep("AecDbDispRepMvBlockRefModel"); var rcp = MvbRep("AecDbDispRepMvBlockRefRcp");
    if (general.IsNull || modelRep.IsNull) throw new InvalidOperationException("This drawing lacks the MV block General/Model display representations.");
    var elevations = new[] { (ids["Front"], new[] { Dir("Front") }), (ids["Back"], new[] { Dir("Back") }), (ids["Left"], new[] { Dir("Left") }), (ids["Right"], new[] { Dir("Right") }) };
    def.DisplayRepresentationDefinitions.Add(MvbRepDef(general, new[] { (ids["Top"], new[] { Dir("Top") }), (ids["Bottom"], new[] { Dir("Bottom") }) }.Concat(elevations).Append((model, new[] { Dir("Other") })).ToArray()));
    def.DisplayRepresentationDefinitions.Add(MvbRepDef(modelRep, (model, all)));
    if (ceilingMounted && !rcp.IsNull)
        def.DisplayRepresentationDefinitions.Add(MvbRepDef(rcp, new[] { (ids["Bottom"], new[] { Dir("Top"), Dir("Bottom") }) }.Concat(elevations).Append((model, new[] { Dir("Other") })).ToArray()));
    report.Add($"definition {name} ({def.Handle}): \"{def.Description}\"");

    if (insertAt.HasValue)
    {
        var refLayer = layer ?? (layerKey != null ? MvbLayerForKey(layerKey) : null);
        if (layer != null) MvbEnsureLayer(layer);
        if (refLayer == null) report.Add($"WARNING: layer key '{layerKey}' is not in this drawing's layer standard; the reference is on the current layer.");
        var mv = new Autodesk.Aec.DatabaseServices.MultiViewBlockReference();
        mv.SetDatabaseDefaults(db); mv.SetToStandard(db); mv.BlockDefId = def.ObjectId;
        mv.Location = insertAt.Value; mv.Rotation = rotationDegrees * Math.PI / 180; mv.Scale = new Scale3d(1);
        var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
        ms.AppendEntity(mv); tr.AddNewlyCreatedDBObject(mv, true);
        if (refLayer != null) mv.Layer = refLayer;
        mv.RecordGraphicsModified(true);
        report.Add($"reference {mv.Handle} at ({insertAt.Value.X:0.###}, {insertAt.Value.Y:0.###}, {insertAt.Value.Z:0.###}) rotation {rotationDegrees} on {mv.Layer}");
    }
    MvbParts.Clear();
    report.AddRange(MvbNotes); MvbNotes.Clear();
    return string.Join("\n", report);
}

// ---------------------------------------------------------------- checks and cleanup

// Which view block each display rep shows in each direction, and what each block holds.
string MvbDescribe(string name)
{
    var defs = new Autodesk.Aec.DatabaseServices.DictionaryMultiViewBlockDefinition(db);
    var def = (Autodesk.Aec.DatabaseServices.MultiViewBlockDefinition)tr.GetObject(defs.GetAt(name), OpenMode.ForRead);
    var lines = new List<string> { $"{name}: \"{def.Description}\"" };
    var dirs = (Autodesk.Aec.DatabaseServices.ViewDirection[])Enum.GetValues(typeof(Autodesk.Aec.DatabaseServices.ViewDirection));
    var blocks = new HashSet<ObjectId>();
    foreach (Autodesk.Aec.DatabaseServices.MultiViewBlockDisplayRepresentationDefinition rep in def.DisplayRepresentationDefinitions)
    {
        var ro = tr.GetObject(rep.DisplayRepresentationId, OpenMode.ForRead);
        lines.Add("  " + (ro.GetType().GetProperty("Name")?.GetValue(ro) ?? "?"));
        var covered = new HashSet<Autodesk.Aec.DatabaseServices.ViewDirection>();
        foreach (Autodesk.Aec.DatabaseServices.MultiViewBlockViewDefinition v in rep.ViewDefinitions)
        {
            var on = dirs.Where(d => v.IsViewOn(d)).ToArray(); foreach (var d in on) covered.Add(d); blocks.Add(v.BlockId);
            lines.Add($"    {((BlockTableRecord)tr.GetObject(v.BlockId, OpenMode.ForRead)).Name} -> {string.Join(", ", on)}");
        }
        var missing = dirs.Where(d => !covered.Contains(d)).ToArray();
        if (missing.Length > 0) lines.Add("    (nothing on " + string.Join(", ", missing) + ")");
    }
    foreach (var id in blocks)
    {
        var b = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead); Extents3d? e = null; int n = 0; var bad = new HashSet<string>();
        foreach (ObjectId eid in b) { var en = (Entity)tr.GetObject(eid, OpenMode.ForRead); n++;
            if (en.Layer != "0" && !(en is DBPoint && en.Layer == "Defpoints")) bad.Add("layer " + en.Layer);
            if (!(en is DBPoint)) try { var x = en.GeometricExtents; if (e == null) e = x; else { var y = e.Value; y.AddExtents(x); e = y; } } catch { } }
        var ex = e.HasValue ? $"({e.Value.MinPoint.X:0.##}, {e.Value.MinPoint.Y:0.##}, {e.Value.MinPoint.Z:0.##}) to ({e.Value.MaxPoint.X:0.##}, {e.Value.MaxPoint.Y:0.##}, {e.Value.MaxPoint.Z:0.##})" : "empty";
        lines.Add($"  {b.Name}: {n} entities, {ex}, units {b.Units}{(bad.Count > 0 ? "; " + string.Join(", ", bad) : "")}");
    }
    return string.Join("\n", lines);
}
// Erase a definition and its view blocks (for rebuilding). References are erased only when asked.
string MvbRemove(string name, bool eraseReferences = false)
{
    var defs = new Autodesk.Aec.DatabaseServices.DictionaryMultiViewBlockDefinition(db);
    if (!defs.Has(name, tr)) return $"{name}: no such definition";
    var defId = defs.GetAt(name); int refs = 0;
    var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
    foreach (ObjectId id in ms) if (id.ObjectClass.DxfName == "AEC_MVBLOCK_REF" && tr.GetObject(id, OpenMode.ForRead) is Autodesk.Aec.DatabaseServices.MultiViewBlockReference r && r.BlockDefId == defId)
    { if (!eraseReferences) throw new InvalidOperationException($"{name} is referenced; pass eraseReferences: true."); r.UpgradeOpen(); r.Erase(); refs++; }
    var def = (Autodesk.Aec.DatabaseServices.MultiViewBlockDefinition)tr.GetObject(defId, OpenMode.ForWrite);
    var blocks = new HashSet<ObjectId>();
    foreach (Autodesk.Aec.DatabaseServices.MultiViewBlockDisplayRepresentationDefinition rep in def.DisplayRepresentationDefinitions)
        foreach (Autodesk.Aec.DatabaseServices.MultiViewBlockViewDefinition v in rep.ViewDefinitions) blocks.Add(v.BlockId);
    // Erased names stay taken until the transaction commits, so rename first: the same call can then rebuild.
    var tomb = "zz-erased-" + Guid.NewGuid().ToString("N").Substring(0, 8);
    defs.Rename(name, tomb, tr); def.Erase(); int erased = 0;
    foreach (var id in blocks) { var b = (BlockTableRecord)tr.GetObject(id, OpenMode.ForWrite); if (b.Name.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase)) { b.Name = tomb + "-" + erased; b.Erase(); erased++; } }
    return $"{name}: erased definition, {erased} view blocks, {refs} references";
}
