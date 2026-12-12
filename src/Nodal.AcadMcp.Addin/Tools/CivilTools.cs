using System.Runtime.CompilerServices;
using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

// Civil 3D types are named ONLY through these aliases, and only inside #if CIVIL. Civil 3D
// declares its own Entity, DBObject, Surface and Profile, which collide with AutoCAD's, and on a
// machine without Civil 3D the assembly does not exist, so nothing outside the guarded region may
// name them.
#if CIVIL
using CivDocument = Autodesk.Civil.ApplicationServices.CivilDocument;
using CivEntity = Autodesk.Civil.DatabaseServices.Entity;
using CivSurface = Autodesk.Civil.DatabaseServices.Surface;
using CivTinSurface = Autodesk.Civil.DatabaseServices.TinSurface;
using CivAlignment = Autodesk.Civil.DatabaseServices.Alignment;
using CivProfile = Autodesk.Civil.DatabaseServices.Profile;
using CivCogoPoint = Autodesk.Civil.DatabaseServices.CogoPoint;
using CivPolylineOptions = Autodesk.Civil.DatabaseServices.PolylineOptions;
using CivStyle = Autodesk.Civil.DatabaseServices.Styles.StyleBase;
using CivSurfaceSettings = Autodesk.Civil.Settings.SettingsSurface;
using CivAlignmentSettings = Autodesk.Civil.Settings.SettingsAlignment;
using CivProfileSettings = Autodesk.Civil.Settings.SettingsProfile;
#endif

namespace Nodal.AcadMcp.Addin.Tools;

/// <summary>
/// Civil 3D: surfaces, alignments, profiles and COGO points.
///
/// JIT SAFETY. The same contract as the AutoCAD Architecture modules: every handler goes through
/// <see cref="Reg"/>, which calls <see cref="ProductSupport.RequireCivil"/> first, and every
/// implementation that names a Civil 3D type is its own [MethodImpl(NoInlining)] method, so the
/// runtime never looks for the Civil 3D assembly in a session that does not have it.
///
/// NAMES, NOT HANDLES, IDENTIFY CIVIL OBJECTS to the people who use them, so every tool that
/// takes a surface, alignment or profile accepts its name or its handle.
///
/// STYLES. Every Civil 3D object needs a style, and styles come from the drawing template. A
/// drawing started from a plain AutoCAD template has only the "Standard" ones Civil 3D adds on
/// first use. The create tools take a style by name; otherwise they use the one the drawing's
/// own feature settings name for new objects (what Civil 3D's dialogs would offer), or failing
/// that the drawing's first, and say which they used.
/// </summary>
internal static class CivilTools
{
    private const int DefaultLimit = 500;
    private const int MaxLimit = 5000;

    internal static void Register()
    {
        Reg("civil_status",
            "What this Civil 3D drawing holds: drawing units and coordinate system, and how many "
          + "surfaces, alignments, profiles, sites, COGO points, point groups, corridors and "
          + "pipe networks it has. Call this first in a Civil 3D drawing. Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => Status(ctx)));

        Reg("list_civil_styles",
            "The Civil 3D style names available in this drawing, by 'kind': surface, alignment, "
          + "profile, point, alignmentLabelSet or profileLabelSet (omit for all of them). Styles "
          + "come from the drawing template; unless told otherwise, the create tools use the "
          + "drawing's default for new objects of that kind. Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => Styles(ctx, a)));

        Reg("list_surfaces",
            "Every Civil 3D surface: name, handle, type (TinSurface, GridSurface, a volume "
          + "surface), style, layer, whether it is a data reference, point count, minimum, "
          + "maximum and mean elevation, and for a TIN its triangle count and 2D and 3D area. "
          + "Optional: 'name' (keep surfaces whose name contains this text), 'limit' (default "
          + "500, max 5000), 'offset'. Returns { surfaces, count, total, offset, limit, "
          + "truncated }. Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => Surfaces(ctx, a)));

        Reg("create_tin_surface",
            "Create a Civil 3D TIN surface. Required: 'name'. Optional: 'points' ([[x,y,z],...], "
          + "three or more, added as surface vertices), 'style' (a surface style name; default "
          + "the drawing's default for new surfaces), 'layer', 'description'. Returns the surface's handle, the "
          + "style used and its statistics. Add more points later with add_surface_points. "
          + "One undo step.",
            mutating: true, a => Acad.Write<object?>(ctx => CreateTinSurface(ctx, a)));

        Reg("add_surface_points",
            "Add vertices to a TIN surface. Required: 'surface' (name or handle) and 'points' "
          + "([[x,y,z],...]). Returns the surface's new statistics. One undo step.",
            mutating: true, a => Acad.Write<object?>(ctx => AddSurfacePoints(ctx, a)));

        Reg("get_surface_elevations",
            "Read a surface's elevation at points. Required: 'surface' (name or handle) and "
          + "'points' ([[x,y],...]). Returns one elevation per point, null where the point is "
          + "outside the surface. Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => SurfaceElevations(ctx, a)));

        Reg("list_alignments",
            "Every Civil 3D alignment: name, handle, type, length, start and end station, site, "
          + "style, layer, how many lines, curves and spirals it is made of, how many profiles "
          + "it has, and whether it is a data reference. Optional: 'name' (keep alignments whose "
          + "name contains this text), 'limit' (default 500, max 5000), 'offset'. Returns "
          + "{ alignments, count, total, offset, limit, truncated }. Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => Alignments(ctx, a)));

        Reg("create_alignment",
            "Create a Civil 3D alignment from a polyline. Required: 'name' and 'handle' (a "
          + "lightweight polyline; its direction is the direction of increasing station). "
          + "Optional: 'style' and 'labelSet' (names; default the drawing's defaults for new "
          + "alignments), 'layer' (default the current layer), 'site' (a site name; default none, a siteless "
          + "alignment), 'addCurves' (default false: true adds a curve between tangents that "
          + "meet at a corner), 'eraseSource' (default false: the polyline is kept). Returns the "
          + "alignment's handle, length and stations. One undo step.",
            mutating: true, a => Acad.Write<object?>(ctx => CreateAlignment(ctx, a)));

        Reg("convert_alignment_stations",
            "Convert between drawing coordinates and an alignment's stations. Required: "
          + "'alignment' (name or handle), and either 'points' ([[x,y],...], each answered "
          + "with its station and offset: negative offset is left of the alignment looking up "
          + "station) or 'stations' ([[station, offset],...] or [station,...], each answered "
          + "with its x and y). A point beyond the ends of the alignment answers null. "
          + "Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => ConvertStations(ctx, a)));

        Reg("list_profiles",
            "The profiles of one alignment ('alignment': name or handle) or of every alignment: "
          + "name, handle, type (existing ground, finished ground and so on), alignment, start "
          + "and end station, length, minimum and maximum elevation, style. Optional: 'name' "
          + "(keep profiles whose name contains this text), 'limit' (default 500, max 5000), "
          + "'offset'. Returns { profiles, count, total, offset, limit, truncated }. Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => Profiles(ctx, a)));

        Reg("create_surface_profile",
            "Create an existing-ground profile: the elevations of a surface along an alignment. "
          + "Required: 'alignment' and 'surface' (each a name or handle). Optional: 'name' "
          + "(default '<surface> along <alignment>'), 'style' and 'labelSet' (names; default "
          + "the drawing's defaults for new profiles), 'layer' (default the current layer). "
          + "Returns the profile's handle, stations and elevation range. The profile is data: drawing it "
          + "needs a profile view, which this tool does not make. One undo step.",
            mutating: true, a => Acad.Write<object?>(ctx => CreateSurfaceProfile(ctx, a)));

        Reg("get_profile_elevations",
            "Read a profile's elevation at stations. Required: 'profile' (a handle, or a name "
          + "together with 'alignment') and 'stations' ([station,...]). Returns one elevation "
          + "per station, null outside the profile. Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => ProfileElevations(ctx, a)));

        Reg("list_cogo_points",
            "Civil 3D COGO points: number, name, easting, northing, elevation, raw and full "
          + "description, handle. Optional: 'description' (keep points whose raw description "
          + "contains this text), 'limit' (default 500, max 5000), 'offset'. Returns { items, "
          + "total, offset, limit, truncated }. Read-only.",
            mutating: false, a => Acad.Read<object?>(ctx => CogoPoints(ctx, a)));

        Reg("create_cogo_points",
            "Create Civil 3D COGO points. Required: 'points' ([[x,y,z],...]; x is the easting, "
          + "y the northing). Optional: 'description' (the raw description given to every "
          + "point; description keys in the drawing then set style and layer). Point numbers "
          + "are the next free ones. Returns each point's number and handle. One undo step.",
            mutating: true, a => Acad.Write<object?>(ctx => CreateCogoPoints(ctx, a)));
    }

    /// <summary>Registers a tool that fails with civil_unavailable outside Civil 3D, before any Civil type is touched.</summary>
    private static void Reg(string name, string description, bool mutating, ToolHandler impl) =>
        Router.Register(name, description, mutating, args =>
        {
            ProductSupport.RequireCivil();
            return impl(args);
        });

    // ---------------------------------------------------------------- argument helpers (Civil-free)

    private static bool Has(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v)
        && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    /// <summary>The page a list tool was asked for, and the text a name has to contain.</summary>
    private static (int Limit, int Offset, string? Filter) Paging(JsonElement a) =>
        (Math.Clamp(Args.IntOpt(a, "limit", DefaultLimit), 1, MaxLimit), Math.Max(0, Args.IntOpt(a, "offset", 0)), Args.StrOpt(a, "name"));

    private static bool Named(string? name, string? filter) =>
        string.IsNullOrEmpty(filter) || (name ?? string.Empty).Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static List<Point3d> Points(JsonElement a, string name, int least)
    {
        if (!Has(a, name) || a.GetProperty(name) is not { ValueKind: JsonValueKind.Array } list)
            throw new AcadMcpException("bad_argument", $"'{name}' must be an array of points, each like [x, y, z].");
        var points = new List<Point3d>();
        var index = 0;
        foreach (var item in list.EnumerateArray())
        {
            var c = Args.Coordinates(item, $"{name}[{index++}]");
            points.Add(new Point3d(c[0], c[1], c.Length > 2 ? c[2] : 0));
        }
        if (points.Count < least)
            throw new AcadMcpException("bad_argument", $"'{name}' needs at least {least} points; got {points.Count}.");
        return points;
    }

    private static double R(double value) => Math.Round(value, 6);

#if CIVIL

    // ---------------------------------------------------------------- lookups

    private static CivDocument Civil(AcadContext ctx) => CivDocument.GetCivilDocument(ctx.Db);

    /// <summary>
    /// Finds a Civil object among <paramref name="ids"/> by name, or failing that by handle.
    /// The constraint is DBObject on purpose: a constraint is resolved when the class loads,
    /// so one naming a Civil 3D type would stop every tool here registering outside Civil 3D.
    /// </summary>
    private static T Find<T>(AcadContext ctx, ObjectIdCollection ids, string key, string what, OpenMode mode = OpenMode.ForRead)
        where T : DBObject
    {
        foreach (ObjectId id in ids)
            if (ctx.Tr.GetObject(id, OpenMode.ForRead) is T named
                && named is CivEntity entity
                && string.Equals(entity.Name, key, StringComparison.OrdinalIgnoreCase))
                return mode == OpenMode.ForRead ? named : (T)ctx.Tr.GetObject(id, mode);

        ObjectId byHandle;
        try { byHandle = Acad.ToObjectId(ctx.Db, key); }
        catch (AcadMcpException) { byHandle = ObjectId.Null; }
        if (!byHandle.IsNull && ids.Contains(byHandle) && ctx.Tr.GetObject(byHandle, mode) is T found) return found;

        throw new AcadMcpException("not_found", $"No {what} with the name or handle '{key}'.",
            $"List them with list_{what.Replace(' ', '_')}s.");
    }

    private static CivSurface FindSurface(AcadContext ctx, string key, OpenMode mode = OpenMode.ForRead) =>
        Find<CivSurface>(ctx, Civil(ctx).GetSurfaceIds(), key, "surface", mode);

    private static CivAlignment FindAlignment(AcadContext ctx, string key, OpenMode mode = OpenMode.ForRead) =>
        Find<CivAlignment>(ctx, Civil(ctx).GetAlignmentIds(), key, "alignment", mode);

    private static string? NameOf(AcadContext ctx, ObjectId id)
    {
        if (id.IsNull) return null;
        try
        {
            return ctx.Tr.GetObject(id, OpenMode.ForRead) switch
            {
                CivStyle style => style.Name,
                CivEntity entity => entity.Name,
                SymbolTableRecord record => record.Name,
                _ => null,
            };
        }
        catch (System.Exception) { return null; }
    }

    private static List<(string Name, ObjectId Id)> StyleList(AcadContext ctx, IEnumerable<ObjectId> styles)
    {
        var list = new List<(string, ObjectId)>();
        foreach (var id in styles)
            if (NameOf(ctx, id) is { } name) list.Add((name, id));
        return list;
    }

    /// <summary>
    /// The style asked for by name. When none was asked for: the one the drawing's feature
    /// settings name for new objects (<paramref name="drawingDefault"/>), or the drawing's first.
    /// </summary>
    private static (string Name, ObjectId Id) PickStyle(AcadContext ctx, IEnumerable<ObjectId> styles, string? wanted,
        string kind, Func<ObjectId>? drawingDefault = null)
    {
        var all = StyleList(ctx, styles);
        if (wanted is not null)
        {
            foreach (var style in all)
                if (string.Equals(style.Name, wanted, StringComparison.OrdinalIgnoreCase)) return style;
            throw new AcadMcpException("not_found", $"No {kind} style named '{wanted}'.",
                "This drawing has: " + (all.Count == 0 ? "none" : string.Join(", ", all.Take(20).Select(s => s.Name))) + ".");
        }
        if (all.Count == 0)
            throw new AcadMcpException("no_styles", $"This drawing has no {kind} styles.",
                "Start the drawing from a Civil 3D template (one of the _Autodesk Civil 3D .dwt files), which carries the styles.");

        if (drawingDefault is not null)
        {
            ObjectId preferred;
            try { preferred = drawingDefault(); }
            catch (System.Exception) { preferred = ObjectId.Null; }   // settings Civil 3D has not set up
            foreach (var style in all)
                if (style.Id == preferred) return style;
        }
        return all[0];
    }

    private static ObjectId LayerId(AcadContext ctx, string? layer)
    {
        if (layer is null) return ctx.Db.Clayer;
        var table = (LayerTable)ctx.Tr.GetObject(ctx.Db.LayerTableId, OpenMode.ForRead);
        if (!table.Has(layer)) throw new AcadMcpException("not_found", $"No layer named '{layer}'.");
        return table[layer];
    }

    // ---------------------------------------------------------------- status and styles

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? Status(AcadContext ctx)
    {
        var civil = Civil(ctx);

        string? units = null, zone = null;
        try
        {
            var settings = civil.Settings.DrawingSettings.UnitZoneSettings;
            units = settings.DrawingUnits.ToString();
            // A drawing with no coordinate system assigned reports "." rather than nothing.
            var code = settings.CoordinateSystemCode?.Trim();
            zone = string.IsNullOrEmpty(code) || code == "." ? null : code;
        }
        catch (System.Exception) { /* a drawing Civil 3D has not set up yet */ }

        var alignments = civil.GetAlignmentIds();
        var profiles = 0;
        foreach (ObjectId id in alignments)
            if (ctx.Tr.GetObject(id, OpenMode.ForRead) is CivAlignment alignment)
                profiles += alignment.GetProfileIds().Count;

        return new
        {
            product = ProductSupport.Product.Name,
            drawingUnits = units,
            coordinateSystem = zone,
            surfaces = civil.GetSurfaceIds().Count,
            alignments = alignments.Count,
            profiles,
            sites = civil.GetSiteIds().Count,
            cogoPoints = (int)civil.CogoPoints.Count,
            pointGroups = civil.PointGroups.Count,
            corridors = civil.CorridorCollection.Count,
            pipeNetworks = civil.GetPipeNetworkIds().Count,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? Styles(AcadContext ctx, JsonElement a)
    {
        var styles = Civil(ctx).Styles;
        var kinds = new (string Kind, Func<IEnumerable<ObjectId>> Get)[]
        {
            ("surface", () => styles.SurfaceStyles),
            ("alignment", () => styles.AlignmentStyles),
            ("profile", () => styles.ProfileStyles),
            ("point", () => styles.PointStyles),
            ("alignmentLabelSet", () => styles.LabelSetStyles.AlignmentLabelSetStyles),
            ("profileLabelSet", () => styles.LabelSetStyles.ProfileLabelSetStyles),
        };

        var wanted = Args.StrOpt(a, "kind");
        if (wanted is not null && !kinds.Any(k => string.Equals(k.Kind, wanted, StringComparison.OrdinalIgnoreCase)))
            throw new AcadMcpException("bad_argument", $"Unknown kind '{wanted}'.",
                "Use " + string.Join(", ", kinds.Select(k => k.Kind)) + ".");

        var result = new Dictionary<string, List<string>>();
        foreach (var (kind, get) in kinds)
            if (wanted is null || string.Equals(kind, wanted, StringComparison.OrdinalIgnoreCase))
                result[kind] = StyleList(ctx, get()).Select(s => s.Name).ToList();
        return result;
    }

    // ---------------------------------------------------------------- surfaces

    private static object Describe(AcadContext ctx, CivSurface surface)
    {
        int? points = null, triangles = null;
        double? low = null, high = null, mean = null, area2d = null, area3d = null;
        try
        {
            var general = surface.GetGeneralProperties();
            points = general.NumberOfPoints;
            if (points > 0) { low = R(general.MinimumElevation); high = R(general.MaximumElevation); mean = R(general.MeanElevation); }
        }
        catch (System.Exception) { /* an empty or out-of-date surface has no statistics */ }

        if (surface is CivTinSurface tin)
        {
            try { triangles = tin.GetTinProperties().NumberOfTriangles; } catch (System.Exception) { }
            try
            {
                var terrain = tin.GetTerrainProperties();
                area2d = R(terrain.SurfaceArea2D);
                area3d = R(terrain.SurfaceArea3D);
            }
            catch (System.Exception) { }
        }

        return new
        {
            name = surface.Name,
            handle = surface.Handle.ToString(),
            type = surface.GetType().Name,
            style = NameOf(ctx, surface.StyleId),
            layer = surface.Layer,
            isReference = surface.IsReferenceObject,
            description = string.IsNullOrEmpty(surface.Description) ? null : surface.Description,
            points,
            triangles,
            minElevation = low,
            maxElevation = high,
            meanElevation = mean,
            area2d,
            area3d,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? Surfaces(AcadContext ctx, JsonElement a)
    {
        var (limit, offset, filter) = Paging(a);
        var items = new List<object>();
        var total = 0;
        foreach (ObjectId id in Civil(ctx).GetSurfaceIds())
        {
            if (ctx.Tr.GetObject(id, OpenMode.ForRead) is not CivSurface surface || !Named(surface.Name, filter)) continue;
            // Rows outside the page are counted, not described: a description reads statistics.
            if (total++ < offset || items.Count >= limit) continue;
            items.Add(Describe(ctx, surface));
        }
        return new { count = items.Count, total, offset, limit, truncated = offset + items.Count < total, surfaces = items };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? CreateTinSurface(AcadContext ctx, JsonElement a)
    {
        var name = Args.Str(a, "name").Trim();
        if (name.Length == 0) throw new AcadMcpException("bad_argument", "'name' is empty.");
        var points = Has(a, "points") ? Points(a, "points", 3) : null;

        var civil = Civil(ctx);
        foreach (ObjectId id in civil.GetSurfaceIds())
            if (ctx.Tr.GetObject(id, OpenMode.ForRead) is CivSurface existing && string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                throw new AcadMcpException("exists", $"A surface named '{name}' already exists.");

        var style = PickStyle(ctx, civil.Styles.SurfaceStyles, Args.StrOpt(a, "style"), "surface",
            () => civil.Settings.GetSettings<CivSurfaceSettings>().Styles.SurfaceStyleId.Value);
        var layer = Args.StrOpt(a, "layer");
        if (layer is not null) LayerId(ctx, layer);

        var surfaceId = CivTinSurface.Create(name, style.Id);
        var surface = (CivTinSurface)ctx.Tr.GetObject(surfaceId, OpenMode.ForWrite);
        if (layer is not null) surface.Layer = layer;
        if (Args.StrOpt(a, "description") is { } description) surface.Description = description;

        if (points is not null)
        {
            using var vertices = new Point3dCollection(points.ToArray());
            surface.AddVertices(vertices);
        }

        return new { created = true, styleUsed = style.Name, surface = Describe(ctx, surface) };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? AddSurfacePoints(AcadContext ctx, JsonElement a)
    {
        var points = Points(a, "points", 1);
        if (FindSurface(ctx, Args.Str(a, "surface"), OpenMode.ForWrite) is not CivTinSurface surface)
            throw new AcadMcpException("wrong_type", "Points can only be added to a TIN surface.");
        if (surface.IsReferenceObject)
            throw new AcadMcpException("read_only", "That surface is a data reference; edit it in its source drawing.");

        using var vertices = new Point3dCollection(points.ToArray());
        surface.AddVertices(vertices);
        return new { added = points.Count, surface = Describe(ctx, surface) };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? SurfaceElevations(AcadContext ctx, JsonElement a)
    {
        var surface = FindSurface(ctx, Args.Str(a, "surface"));
        var points = Points(a, "points", 1);

        var elevations = new List<double?>();
        var outside = 0;
        foreach (var p in points)
        {
            try { elevations.Add(R(surface.FindElevationAtXY(p.X, p.Y))); }
            catch (System.Exception) { elevations.Add(null); outside++; }   // Civil 3D throws for a point off the surface
        }
        return new { surface = surface.Name, elevations, outside };
    }

    // ---------------------------------------------------------------- alignments

    private static object Describe(AcadContext ctx, CivAlignment alignment) => new
    {
        name = alignment.Name,
        handle = alignment.Handle.ToString(),
        type = alignment.AlignmentType.ToString(),
        length = R(alignment.Length),
        startStation = R(alignment.StartingStation),
        endStation = R(alignment.EndingStation),
        site = string.IsNullOrEmpty(alignment.SiteName) ? null : alignment.SiteName,
        style = NameOf(ctx, alignment.StyleId),
        layer = alignment.Layer,
        entities = alignment.Entities.Count,
        profiles = alignment.GetProfileIds().Count,
        isReference = alignment.IsReferenceObject,
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? Alignments(AcadContext ctx, JsonElement a)
    {
        var (limit, offset, filter) = Paging(a);
        var items = new List<object>();
        var total = 0;
        foreach (ObjectId id in Civil(ctx).GetAlignmentIds())
        {
            if (ctx.Tr.GetObject(id, OpenMode.ForRead) is not CivAlignment alignment || !Named(alignment.Name, filter)) continue;
            if (total++ < offset || items.Count >= limit) continue;
            items.Add(Describe(ctx, alignment));
        }
        return new { count = items.Count, total, offset, limit, truncated = offset + items.Count < total, alignments = items };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? CreateAlignment(AcadContext ctx, JsonElement a)
    {
        var name = Args.Str(a, "name").Trim();
        if (name.Length == 0) throw new AcadMcpException("bad_argument", "'name' is empty.");

        var sourceId = Acad.ToObjectId(ctx.Db, Args.Str(a, "handle"));
        if (ctx.Tr.GetObject(sourceId, OpenMode.ForRead) is not Polyline)
            throw new AcadMcpException("wrong_type", "'handle' must be a lightweight polyline (LWPOLYLINE).",
                "Draw the route with create_polyline, or convert the curve to a polyline first.");

        var civil = Civil(ctx);
        foreach (ObjectId id in civil.GetAlignmentIds())
            if (ctx.Tr.GetObject(id, OpenMode.ForRead) is CivAlignment existing && string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                throw new AcadMcpException("exists", $"An alignment named '{name}' already exists.");

        var style = PickStyle(ctx, civil.Styles.AlignmentStyles, Args.StrOpt(a, "style"), "alignment",
            () => civil.Settings.GetSettings<CivAlignmentSettings>().StyleSettings.AlignmentStyleId.Value);
        var labels = PickStyle(ctx, civil.Styles.LabelSetStyles.AlignmentLabelSetStyles, Args.StrOpt(a, "labelSet"), "alignment label set",
            () => civil.Settings.GetSettings<CivAlignmentSettings>().StyleSettings.AlignmentLabelSetId.Value);
        var layerId = LayerId(ctx, Args.StrOpt(a, "layer"));

        var siteId = ObjectId.Null;
        if (Args.StrOpt(a, "site") is { Length: > 0 } siteName)
        {
            foreach (ObjectId id in civil.GetSiteIds())
                if (string.Equals(NameOf(ctx, id), siteName, StringComparison.OrdinalIgnoreCase)) siteId = id;
            if (siteId.IsNull) throw new AcadMcpException("not_found", $"No site named '{siteName}'.");
        }

        var options = new CivPolylineOptions
        {
            PlineId = sourceId,
            AddCurvesBetweenTangents = Args.BoolOpt(a, "addCurves", false),
            EraseExistingEntities = Args.BoolOpt(a, "eraseSource", false),
        };
        var alignmentId = CivAlignment.Create(civil, options, name, siteId, layerId, style.Id, labels.Id);
        var alignment = (CivAlignment)ctx.Tr.GetObject(alignmentId, OpenMode.ForRead);

        return new { created = true, styleUsed = style.Name, labelSetUsed = labels.Name, alignment = Describe(ctx, alignment) };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? ConvertStations(AcadContext ctx, JsonElement a)
    {
        var alignment = FindAlignment(ctx, Args.Str(a, "alignment"));
        var hasPoints = Has(a, "points");
        var hasStations = Has(a, "stations");
        if (hasPoints == hasStations)
            throw new AcadMcpException("bad_argument", "Give either 'points' or 'stations'.");

        var results = new List<object?>();
        if (hasPoints)
        {
            foreach (var p in Points(a, "points", 1))
            {
                double station = 0, offset = 0;
                try
                {
                    alignment.StationOffset(p.X, p.Y, ref station, ref offset);
                    results.Add(new { station = R(station), offset = R(offset) });
                }
                catch (System.Exception) { results.Add(null); }   // beyond the ends of the alignment
            }
            return new { alignment = alignment.Name, stationOffsets = results };
        }

        if (a.GetProperty("stations") is not { ValueKind: JsonValueKind.Array } list)
            throw new AcadMcpException("bad_argument", "'stations' must be an array of stations, or of [station, offset] pairs.");
        var index = 0;
        foreach (var item in list.EnumerateArray())
        {
            // Each entry stands alone, so a list may mix bare stations with [station, offset] pairs.
            double[] pair = item.ValueKind switch
            {
                JsonValueKind.Array => Args.Numbers(item, $"stations[{index}]"),
                JsonValueKind.Number => [item.GetDouble()],
                JsonValueKind.String when double.TryParse(item.GetString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var typed) => [typed],
                _ => throw new AcadMcpException("bad_argument", $"'stations[{index}]' must be a station or [station, offset]."),
            };
            index++;
            if (pair.Length is < 1 or > 2)
                throw new AcadMcpException("bad_argument", "Each entry of 'stations' is a station or [station, offset].");
            double x = 0, y = 0;
            try
            {
                alignment.PointLocation(pair[0], pair.Length > 1 ? pair[1] : 0, ref x, ref y);
                results.Add(new[] { R(x), R(y) });
            }
            catch (System.Exception) { results.Add(null); }
        }
        return new { alignment = alignment.Name, points = results };
    }

    // ---------------------------------------------------------------- profiles

    private static object Describe(AcadContext ctx, CivProfile profile)
    {
        double? low = null, high = null;
        try { low = R(profile.ElevationMin); high = R(profile.ElevationMax); } catch (System.Exception) { }
        return new
        {
            name = profile.Name,
            handle = profile.Handle.ToString(),
            type = profile.ProfileType.ToString(),
            alignment = NameOf(ctx, profile.AlignmentId),
            startStation = R(profile.StartingStation),
            endStation = R(profile.EndingStation),
            length = R(profile.Length),
            minElevation = low,
            maxElevation = high,
            style = NameOf(ctx, profile.StyleId),
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? Profiles(AcadContext ctx, JsonElement a)
    {
        var alignments = new List<CivAlignment>();
        if (Args.StrOpt(a, "alignment") is { } key) alignments.Add(FindAlignment(ctx, key));
        else
            foreach (ObjectId id in Civil(ctx).GetAlignmentIds())
                if (ctx.Tr.GetObject(id, OpenMode.ForRead) is CivAlignment alignment) alignments.Add(alignment);

        var (limit, offset, filter) = Paging(a);
        var items = new List<object>();
        var total = 0;
        foreach (var alignment in alignments)
            foreach (ObjectId id in alignment.GetProfileIds())
            {
                if (ctx.Tr.GetObject(id, OpenMode.ForRead) is not CivProfile profile || !Named(profile.Name, filter)) continue;
                if (total++ < offset || items.Count >= limit) continue;
                items.Add(Describe(ctx, profile));
            }
        return new { count = items.Count, total, offset, limit, truncated = offset + items.Count < total, profiles = items };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? CreateSurfaceProfile(AcadContext ctx, JsonElement a)
    {
        var alignment = FindAlignment(ctx, Args.Str(a, "alignment"));
        var surface = FindSurface(ctx, Args.Str(a, "surface"));
        var name = Args.StrOpt(a, "name") ?? $"{surface.Name} along {alignment.Name}";

        foreach (ObjectId id in alignment.GetProfileIds())
            if (string.Equals(NameOf(ctx, id), name, StringComparison.OrdinalIgnoreCase))
                throw new AcadMcpException("exists", $"The alignment already has a profile named '{name}'.");

        var civil = Civil(ctx);
        var style = PickStyle(ctx, civil.Styles.ProfileStyles, Args.StrOpt(a, "style"), "profile",
            () => civil.Settings.GetSettings<CivProfileSettings>().StyleSettings.ProfileStyleId.Value);
        var labels = PickStyle(ctx, civil.Styles.LabelSetStyles.ProfileLabelSetStyles, Args.StrOpt(a, "labelSet"), "profile label set",
            () => civil.Settings.GetSettings<CivProfileSettings>().StyleSettings.ProfileLabelSetId.Value);
        var layerId = LayerId(ctx, Args.StrOpt(a, "layer"));

        var profileId = CivProfile.CreateFromSurface(name, alignment.ObjectId, surface.ObjectId, layerId, style.Id, labels.Id);
        var profile = (CivProfile)ctx.Tr.GetObject(profileId, OpenMode.ForRead);
        return new { created = true, styleUsed = style.Name, labelSetUsed = labels.Name, profile = Describe(ctx, profile) };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? ProfileElevations(AcadContext ctx, JsonElement a)
    {
        var key = Args.Str(a, "profile");
        CivProfile? profile = null;

        if (Args.StrOpt(a, "alignment") is { } alignmentKey)
        {
            foreach (ObjectId id in FindAlignment(ctx, alignmentKey).GetProfileIds())
                if (ctx.Tr.GetObject(id, OpenMode.ForRead) is CivProfile candidate
                    && (string.Equals(candidate.Name, key, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(candidate.Handle.ToString(), key, StringComparison.OrdinalIgnoreCase)))
                    profile = candidate;
        }
        else
        {
            ObjectId byHandle;
            try { byHandle = Acad.ToObjectId(ctx.Db, key); }
            catch (AcadMcpException) { byHandle = ObjectId.Null; }
            if (!byHandle.IsNull) profile = ctx.Tr.GetObject(byHandle, OpenMode.ForRead) as CivProfile;
        }
        if (profile is null)
            throw new AcadMcpException("not_found", $"No profile '{key}'.",
                "Give the profile's handle, or its name together with 'alignment'. List them with list_profiles.");

        if (!Has(a, "stations")) throw new AcadMcpException("bad_argument", "'stations' is required: [station, ...].");
        var elevations = new List<double?>();
        foreach (var station in Args.Numbers(a.GetProperty("stations"), "stations"))
        {
            try { elevations.Add(R(profile.ElevationAt(station))); }
            catch (System.Exception) { elevations.Add(null); }   // a station the profile does not cover
        }
        return new { profile = profile.Name, alignment = NameOf(ctx, profile.AlignmentId), elevations };
    }

    // ---------------------------------------------------------------- COGO points

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? CogoPoints(AcadContext ctx, JsonElement a)
    {
        var limit = Math.Clamp(Args.IntOpt(a, "limit", DefaultLimit), 1, MaxLimit);
        var offset = Math.Max(0, Args.IntOpt(a, "offset", 0));
        var filter = Args.StrOpt(a, "description");

        var items = new List<object>();
        var total = 0;
        foreach (var id in Civil(ctx).CogoPoints)
        {
            if (ctx.Tr.GetObject(id, OpenMode.ForRead) is not CivCogoPoint point) continue;
            if (filter is not null && (point.RawDescription ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (total++ < offset || items.Count >= limit) continue;
            items.Add(new
            {
                number = point.PointNumber,
                name = string.IsNullOrEmpty(point.PointName) ? null : point.PointName,
                easting = R(point.Easting),
                northing = R(point.Northing),
                elevation = R(point.Elevation),
                rawDescription = point.RawDescription,
                fullDescription = point.FullDescription,
                handle = point.Handle.ToString(),
            });
        }
        return new { items, total, offset, limit, truncated = total > offset + items.Count };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? CreateCogoPoints(AcadContext ctx, JsonElement a)
    {
        var points = Points(a, "points", 1);
        var description = Args.StrOpt(a, "description");
        var civil = Civil(ctx);

        using var locations = new Point3dCollection(points.ToArray());
        var ids = description is null
            ? civil.CogoPoints.Add(locations, true)
            : civil.CogoPoints.Add(locations, description, true);

        var created = new List<object>();
        foreach (ObjectId id in ids)
            if (ctx.Tr.GetObject(id, OpenMode.ForRead) is CivCogoPoint point)
                created.Add(new { number = point.PointNumber, handle = point.Handle.ToString() });
        return new { created = created.Count, points = created, total = (int)civil.CogoPoints.Count };
    }

#else

    // Compiled on a machine without Civil 3D. Reg() answers civil_unavailable before reaching any
    // of these, so they exist only to satisfy the compiler and keep the tool names published.

    private static object? Status(AcadContext ctx) => throw Unavailable();
    private static object? Styles(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? Surfaces(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? CreateTinSurface(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? AddSurfacePoints(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? SurfaceElevations(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? Alignments(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? CreateAlignment(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? ConvertStations(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? Profiles(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? CreateSurfaceProfile(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? ProfileElevations(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? CogoPoints(AcadContext ctx, JsonElement a) => throw Unavailable();
    private static object? CreateCogoPoints(AcadContext ctx, JsonElement a) => throw Unavailable();

    private static AcadMcpException Unavailable() =>
        new("civil_unavailable",
            "This build of the add-in was compiled without the Civil 3D assemblies.",
            "Rebuild on a machine with Civil 3D installed to enable the civil tools.");

#endif
}
