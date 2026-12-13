using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Nodal.AcadMcp.Contracts;

namespace Nodal.AcadMcp.Addin.Tools;

/// <summary>
/// Making block definitions the way a careful drafter does, and checking them.
///
/// These tools exist because every rule they enforce was once broken by hand-written code:
/// linework left on the layer it was drawn on instead of layer 0 and ByBlock, so the block
/// ignored the layer it was inserted on; one wipeout over a whole object, hiding what should
/// show between its parts; masks that worked in the session and failed after a save, because
/// the order entities were created in is not a stored draw order; an edge two parts share drawn
/// twice. create_block takes shapes back to front and does all of it in one undo step, and
/// check_block reads a definition back and says what a reviewer would.
///
/// Every entity created here is appended to its owner in the same statement that finishes it,
/// and disposed if that fails: an entity left outside the database is deleted later on the
/// garbage collector's thread, which AutoCAD does not survive reliably.
/// </summary>
internal static class BlockAuthoringTools
{
    private const int MaxListed = 20;
    private const int MaxCurvesTested = 400;

    internal static void Register()
    {
        Router.Register("create_block",
            "Define a block from clean 2D linework, the way a drafter would: everything on layer 0 "
          + "with colour, linetype, lineweight and plot style ByBlock (so a reference takes the "
          + "properties of the layer it is inserted on), block units and a description set, and "
          + "the draw order stored. Required: 'name'. Give the geometry ONE of two ways. "
          + "(1) 'shapes': an array listed BACK TO FRONT. Each shape: 'name' (for the report), "
          + "'outline' (a closed boundary as [[x,y],...] or [[x,y,bulge],...]; bulge is the "
          + "tangent of a quarter of the arc's angle for the piece leaving that vertex, positive "
          + "counter-clockwise, 0 straight), 'mask' (true puts a wipeout the size of that outline "
          + "behind the shape's own lines, hiding whatever was listed before it), 'lines' (more "
          + "linework inside the shape: each an open polyline [[x,y,bulge?],...] or "
          + "{points:[...], closed:true}), 'circles' ([[cx,cy,r],...]), 'drawOutline' (default "
          + "true; false keeps the outline for the mask only). "
          + "(2) 'handles': existing entities in the drawing, back to front; they are copied in, "
          + "set to layer 0 and ByBlock unless keepProperties is true, and the originals erased "
          + "unless keepOriginals is true. "
          + "Optional: 'basePoint' ([x,y]; that point of the geometry becomes the block's "
          + "insertion point, default the origin), 'description', 'units' (inches, feet, "
          + "millimeters, centimeters, meters, unitless; default the drawing's INSUNITS), "
          + "'explodable' (default true), 'uniformScale' (default false), 'maskTolerance' (how far "
          + "a mask's straight edges may stray from an arc of its outline; default 1/5000 of the "
          + "block's size), 'replace' (default false: an existing name is an error; true "
          + "redefines it and every reference follows; a dynamic block is refused). "
          + "How to draw the shapes: construct them from the object's real dimensions rather "
          + "than tracing a picture: a few lines and circular arcs with tangent joins, "
          + "symmetric about the centreline, no splines. Where parts only touch, do not overlap "
          + "them and do not mask: stop a part at its neighbour and draw a shared edge once, in "
          + "the shape on top, the neighbour being an open polyline whose ends land on it. Use "
          + "'mask' only where one part really is in front of another, one mask per shape, never "
          + "one mask over the whole object (openings between legs must stay see-through). "
          + "Conventional base points: a plan at the middle of the back edge with the front "
          + "toward -Y, a front view at the middle of the bottom, a side view at the back bottom "
          + "corner. Returns the block's handle, extents and size, counts, each shape's entity "
          + "handles (to tell them apart later, for example in the Block Editor), and WIPEOUTFRAME "
          + "when masks were made (1 shows and plots mask edges; 2 shows without plotting; 0 "
          + "hides them). Run check_block on the result. One undo step.",
            mutating: true,
            args => Acad.Write<object?>(ctx => CreateBlock(ctx, args)));

        Router.Register("check_block",
            "Review one block definition ('name') the way a careful drafter would, and return "
          + "what is wrong in 'issues' (empty and clean:true when nothing is). Checks: entities "
          + "off layer 0 or with a fixed colour, linetype or lineweight instead of ByBlock; "
          + "missing block units or description; splines and ellipses where lines and arcs "
          + "would do; linework that crosses other linework without a mask above it to hide it "
          + "(a part running under its neighbour); ends that stop just short of the line they "
          + "should meet (measured to the true arc, within 'gap', default 1/200 of the block's "
          + "size); lines, arcs or circles drawn twice along each other (a shared edge drawn by "
          + "both parts, or a duplicate); zero-length pieces; a wipeout drawn above all "
          + "the linework or one mask covering the whole block. Also reports, without judging: "
          + "extents and overall size (compare with the object's real dimensions), counts by "
          + "type, lines versus arcs, the draw order back to front (W for a wipeout), and "
          + "whether the view is mirror-symmetric about the vertical line through its base "
          + "point. Optional: 'gap', 'tolerance' (how close counts as touching, default a "
          + "millionth of the block's size), 'maxResults' (default 20 per list). Read-only.",
            mutating: false,
            args => Acad.Read<object?>(ctx => CheckBlock(ctx, args)));

        Router.Register("create_wipeout",
            "Add one wipeout (a mask that hides what is drawn below it) in the current space or "
          + "inside a block definition. Give its boundary as 'points' ([[x,y],...] or "
          + "[[x,y,bulge],...], closed for you; arcs are cut into chords within 'tolerance', "
          + "default 1/5000 of its size) or as 'handle' of a closed polyline or circle to take the "
          + "shape from. Optional: 'block' (a block definition's name; default the current "
          + "space), 'layer' (default layer 0 with ByBlock properties inside a block, the current "
          + "layer otherwise), 'order' ('back' or 'front' of everything in that block or space; "
          + "default leaves it on top of what exists, below what is drawn later). A wipeout only "
          + "hides what is below it in the STORED draw order: use set_draw_order to place it "
          + "exactly. Mask one shape at a time, never a whole object. Returns the handle and "
          + "WIPEOUTFRAME (1 shows and plots mask edges; 2 shows without plotting; 0 hides "
          + "them). One undo step.",
            mutating: true,
            args => Acad.Write<object?>(ctx => CreateWipeout(ctx, args)));

        Router.Register("set_draw_order",
            "Store the draw order of entities, in model space, a layout or a block definition. "
          + "The order entities were created in is not stored, so a mask that looks right in "
          + "the session can stop hiding after the drawing is reopened or the block is edited; "
          + "this writes the order into the drawing. Required: 'handles' (all in the same block "
          + "or space) and 'order': 'front', 'back', 'above' or 'below' (with 'reference', the "
          + "handle to go above or below), or 'sequence' (the handles ARE the order, back to "
          + "front; entities not listed keep their places around them). Returns the owner and "
          + "the resulting order, back to front. One undo step.",
            mutating: true,
            args => Acad.Write<object?>(ctx => SetDrawOrder(ctx, args)));
    }

    // ---------------------------------------------------------------- create_block

    private sealed record Shape(string Name, List<OutlineVertex>? Outline, bool Mask, bool DrawOutline,
        List<(List<OutlineVertex> Points, bool Closed)> Lines, List<double[]> Circles);

    private static object? CreateBlock(AcadContext ctx, JsonElement a)
    {
        var db = ctx.Db;
        var tr = ctx.Tr;

        var name = Args.Str(a, "name").Trim();
        try { SymbolUtilityServices.ValidateSymbolName(name, false); }
        catch (Autodesk.AutoCAD.Runtime.Exception)
        {
            throw new AcadMcpException("bad_argument", $"'{name}' is not a valid block name.",
                "Block names cannot contain < > / \\ \" : ; ? * | , = or `.");
        }

        var hasShapes = Has(a, "shapes");
        var hasHandles = Has(a, "handles");
        if (hasShapes == hasHandles)
            throw new AcadMcpException("bad_argument", "Give the geometry as either 'shapes' or 'handles', not both and not neither.");

        var basePoint = Has(a, "basePoint") ? Args.Point(a, "basePoint") : Point3d.Origin;
        var shift = basePoint.GetAsVector();
        var units = Units(Args.StrOpt(a, "units"), db.Insunits);
        var description = Args.StrOpt(a, "description");
        var replace = Args.BoolOpt(a, "replace", false);
        var explodable = Args.BoolOpt(a, "explodable", true);
        var uniform = Args.BoolOpt(a, "uniformScale", false);
        var keepProperties = Args.BoolOpt(a, "keepProperties", false);
        var keepOriginals = Args.BoolOpt(a, "keepOriginals", false);

        // Read and check every argument before anything in the drawing changes.
        var shapes = hasShapes ? Shapes(a.GetProperty("shapes")) : [];
        var sources = hasHandles ? Args.StrArray(a, "handles").Select(h => Acad.ToObjectId(db, h)).ToList() : [];
        if (hasHandles && sources.Count == 0)
            throw new AcadMcpException("bad_argument", "'handles' is empty.");
        if (sources.Distinct().Count() != sources.Count)
            throw new AcadMcpException("bad_argument", "'handles' lists an entity twice.");
        foreach (var id in sources)
        {
            if (tr.GetObject(id, OpenMode.ForRead) is not Entity entity)
                throw new AcadMcpException("wrong_type", $"'{id.Handle}' is not a drawing entity.");
            // The originals are erased afterwards, and a locked layer is the drawing's way of
            // saying its objects stay. Refuse before anything changes rather than part way.
            if (!keepOriginals && ((LayerTableRecord)tr.GetObject(entity.LayerId, OpenMode.ForRead)).IsLocked)
                throw new AcadMcpException("locked_layer",
                    $"'{id.Handle}' is on the locked layer '{entity.Layer}', so it cannot be moved into the block.",
                    "Pass keepOriginals:true to copy it and leave the original, or unlock the layer.");
        }

        var size = Size(shapes);
        var maskTolerance = Args.DblOpt(a, "maskTolerance", Math.Max(size / 5000, 1e-9));
        if (maskTolerance <= 0) throw new AcadMcpException("bad_argument", "'maskTolerance' must be greater than 0.");

        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        BlockTableRecord btr;
        var redefined = false;
        if (bt.Has(name))
        {
            if (!replace)
                throw new AcadMcpException("exists", $"A block named '{name}' already exists.",
                    "Pass replace:true to redefine it (every reference follows), or choose another name.");
            btr = (BlockTableRecord)tr.GetObject(bt[name], OpenMode.ForWrite);
            if (btr.IsLayout || btr.IsFromExternalReference || btr.IsDynamicBlock)
                throw new AcadMcpException("not_supported",
                    $"'{name}' is a layout, an external reference or a dynamic block, and cannot be redefined here.");
            var inside = new HashSet<ObjectId>(btr.Cast<ObjectId>());
            if (sources.Any(inside.Contains))
                throw new AcadMcpException("bad_argument", "'handles' names entities that are inside the block being replaced.");
            // Anything that draws this block, or a block that holds it, would be copied into the
            // block itself: a definition that contains itself, which AutoCAD cannot draw. A
            // reference draws its block, and a leader or dimension draws its block and arrowheads.
            foreach (var id in sources)
                if (BlocksDrawnBy(tr.GetObject(id, OpenMode.ForRead)).Any(drawn => Holds(tr, drawn, btr.ObjectId, [])))
                    throw new AcadMcpException("bad_argument",
                        $"'{id.Handle}' draws '{name}' or a block that contains it (as a block reference, or as a leader's or dimension's block or arrowhead), so it cannot go inside '{name}'.",
                        "Explode it first and pass its pieces, or build the block under another name.");
            // Forced open: what is inside a definition being replaced goes, whatever layer it is on.
            foreach (ObjectId id in btr) tr.GetObject(id, OpenMode.ForWrite, false, true).Erase();
            redefined = true;
        }
        else
        {
            bt.UpgradeOpen();
            btr = new BlockTableRecord { Name = name };
            try { bt.Add(btr); tr.AddNewlyCreatedDBObject(btr, true); }
            catch { btr.Dispose(); throw; }
        }

        btr.Origin = Point3d.Origin;
        btr.Units = units;
        btr.Explodable = explodable;
        btr.BlockScaling = uniform ? BlockScaling.Uniform : BlockScaling.Any;
        if (description is not null) btr.Comments = description;

        var order = new ObjectIdCollection();
        var report = new List<object>();
        int masks = 0, lines = 0, arcs = 0, circles = 0;

        if (hasShapes)
        {
            foreach (var shape in shapes)
            {
                string? maskHandle = null;
                var handles = new List<string>();

                if (shape.Mask)
                {
                    var wipeout = AddWipeout(db, tr, btr, Moved(shape.Outline!, shift), maskTolerance, w => ByBlock(db, w));
                    order.Add(wipeout);
                    maskHandle = wipeout.Handle.ToString();
                    masks++;
                }
                if (shape.Outline is not null && shape.DrawOutline)
                    handles.Add(AddPolyline(shape.Outline, true));
                foreach (var (points, closed) in shape.Lines)
                    handles.Add(AddPolyline(points, closed));
                foreach (var c in shape.Circles)
                {
                    var id = Append(tr, btr, new Circle(new Point3d(c[0] - shift.X, c[1] - shift.Y, 0), Vector3d.ZAxis, c[2]), e => ByBlock(db, e));
                    order.Add(id);
                    handles.Add(id.Handle.ToString());
                    circles++;
                }
                report.Add(new { name = shape.Name, mask = maskHandle, entities = handles });
            }

            string AddPolyline(List<OutlineVertex> points, bool closed)
            {
                var moved = Moved(points, shift);
                var pieces = closed ? moved.Count : moved.Count - 1;
                for (var i = 0; i < pieces; i++)
                    if (Math.Abs(moved[i].Bulge) > 1e-12) arcs++; else lines++;

                var id = Append(tr, btr, new Polyline(moved.Count), pl =>
                {
                    for (var i = 0; i < moved.Count; i++)
                        pl.AddVertexAt(i, new Point2d(moved[i].X, moved[i].Y), closed || i < moved.Count - 1 ? moved[i].Bulge : 0, 0, 0);
                    pl.Closed = closed;
                    ByBlock(db, pl);
                });
                order.Add(id);
                return id.Handle.ToString();
            }
        }
        else
        {
            var ids = new ObjectIdCollection(sources.ToArray());
            using var map = new IdMapping();
            db.DeepCloneObjects(ids, btr.ObjectId, map, false);
            var move = Matrix3d.Displacement(-shift);
            var handles = new List<string>();
            foreach (var source in sources)
            {
                var pair = map[source];
                if (!pair.IsCloned) throw new AcadMcpException("copy_failed", $"'{source.Handle}' could not be copied into the block.");
                // The copy is still on its source's layer here, which may be locked.
                var copy = (Entity)tr.GetObject(pair.Value, OpenMode.ForWrite, false, true);
                copy.TransformBy(move);
                if (!keepProperties) ByBlock(db, copy);
                order.Add(copy.ObjectId);
                handles.Add(copy.Handle.ToString());
                // Counted as the shapes path counts what it draws, so the report reads the same.
                switch (copy)
                {
                    case Wipeout: masks++; break;
                    case Line: lines++; break;
                    case Arc: arcs++; break;
                    case Circle: circles++; break;
                    case Polyline pl:
                        var pieces = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                        for (var i = 0; i < pieces; i++)
                            if (Math.Abs(pl.GetBulgeAt(i)) > 1e-12) arcs++; else lines++;
                        break;
                }
            }
            if (!keepOriginals)
                foreach (var source in sources) tr.GetObject(source, OpenMode.ForWrite).Erase();
            report.Add(new { name = "copied", mask = (string?)null, entities = handles });
        }

        // The order entities are appended in is not a stored draw order: write it.
        if (order.Count > 0)
        {
            var table = (DrawOrderTable)tr.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite);
            table.SetRelativeDrawOrder(order);
        }

        var references = 0;
        if (redefined)
            foreach (ObjectId id in btr.GetBlockReferenceIds(true, false))
            {
                // Only a redraw is asked for, so a reference on a locked layer is refreshed as well.
                ((BlockReference)tr.GetObject(id, OpenMode.ForWrite, false, true)).RecordGraphicsModified(true);
                references++;
            }

        var extents = ExtentsOf(tr, btr);
        return new
        {
            name,
            handle = btr.Handle.ToString(),
            redefined,
            referencesUpdated = references,
            units = units.ToString(),
            description = btr.Comments,
            entities = order.Count,
            masks,
            lineSegments = lines,
            arcSegments = arcs,
            circles,
            extents = extents is { } box ? Box(box) : null,
            shapes = report,
            wipeoutFrame = masks > 0 ? WipeoutFrame(db) : null,
            wipeoutFrameNote = masks > 0 ? WipeoutFrameNote(db) : null,
            next = "Run check_block on it, then insert_block to place it.",
        };
    }

    private static List<Shape> Shapes(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) throw Args.WrongType("shapes", "an array of shapes", value);
        var shapes = new List<Shape>();
        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            var label = $"shapes[{index}]";
            if (item.ValueKind != JsonValueKind.Object) throw Args.WrongType(label, "an object", item);

            var outline = Has(item, "outline") ? Vertices(item.GetProperty("outline"), label + ".outline") : null;
            if (outline is { Count: < 2 })
                throw new AcadMcpException("bad_argument", $"{label}.outline needs at least 2 vertices (2 only when both pieces are arcs).");
            var mask = Args.BoolOpt(item, "mask", false);
            if (mask && outline is null)
                throw new AcadMcpException("bad_argument", $"{label} asks for a mask but has no outline to shape it.");

            var lines = new List<(List<OutlineVertex>, bool)>();
            if (Has(item, "lines"))
            {
                var list = item.GetProperty("lines");
                if (list.ValueKind != JsonValueKind.Array) throw Args.WrongType(label + ".lines", "an array of polylines", list);
                var k = 0;
                foreach (var line in list.EnumerateArray())
                {
                    var at = $"{label}.lines[{k++}]";
                    var closed = false;
                    var points = line;
                    if (line.ValueKind == JsonValueKind.Object)
                    {
                        if (!line.TryGetProperty("points", out points)) throw new AcadMcpException("bad_argument", $"{at} needs 'points'.");
                        closed = Args.BoolOpt(line, "closed", false);
                        at += ".points";
                    }
                    var vertices = Vertices(points, at);
                    if (vertices.Count < 2) throw new AcadMcpException("bad_argument", $"{at} needs at least 2 vertices.");
                    lines.Add((vertices, closed));
                }
            }

            var circles = new List<double[]>();
            if (Has(item, "circles"))
            {
                var list = item.GetProperty("circles");
                if (list.ValueKind != JsonValueKind.Array) throw Args.WrongType(label + ".circles", "an array of [cx, cy, radius]", list);
                var k = 0;
                foreach (var circle in list.EnumerateArray())
                {
                    var at = $"{label}.circles[{k++}]";
                    var c = Args.Numbers(circle, at);
                    if (c.Length != 3 || c[2] <= 0) throw new AcadMcpException("bad_argument", $"{at} must be [cx, cy, radius] with a radius above 0.");
                    circles.Add(c);
                }
            }

            if (outline is null && lines.Count == 0 && circles.Count == 0)
                throw new AcadMcpException("bad_argument", $"{label} has no outline, lines or circles.");

            shapes.Add(new Shape(Args.StrOpt(item, "name") ?? $"shape {index + 1}", outline, mask,
                Args.BoolOpt(item, "drawOutline", true), lines, circles));
            index++;
        }
        if (shapes.Count == 0) throw new AcadMcpException("bad_argument", "'shapes' is empty.");
        return shapes;
    }

    private static List<OutlineVertex> Vertices(JsonElement value, string label)
    {
        if (value.ValueKind == JsonValueKind.String) value = ToolArgs.Unwrapped(value, JsonValueKind.Array);
        if (value.ValueKind != JsonValueKind.Array) throw Args.WrongType(label, "an array of [x, y] or [x, y, bulge]", value);
        var list = new List<OutlineVertex>();
        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            var n = Args.Numbers(item, $"{label}[{index}]");
            if (n.Length is < 2 or > 3)
                throw new AcadMcpException("bad_argument", $"{label}[{index}] must be [x, y] or [x, y, bulge].");
            list.Add(new OutlineVertex(n[0], n[1], n.Length == 3 ? n[2] : 0));
            index++;
        }
        return list;
    }

    private static List<OutlineVertex> Moved(List<OutlineVertex> points, Vector3d shift) =>
        points.Select(p => new OutlineVertex(p.X - shift.X, p.Y - shift.Y, p.Bulge)).ToList();

    /// <summary>The larger side of the box around everything the shapes hold: the scale tolerances are taken from.</summary>
    private static double Size(List<Shape> shapes)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Grow(double x, double y) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
        foreach (var shape in shapes)
        {
            foreach (var p in shape.Outline ?? []) Grow(p.X, p.Y);
            foreach (var (points, _) in shape.Lines) foreach (var p in points) Grow(p.X, p.Y);
            foreach (var c in shape.Circles) { Grow(c[0] - c[2], c[1] - c[2]); Grow(c[0] + c[2], c[1] + c[2]); }
        }
        return minX > maxX ? 1 : Math.Max(Math.Max(maxX - minX, maxY - minY), 1e-6);
    }

    /// <summary>
    /// Whether the block definition is <paramref name="target"/> or draws it, directly or inside
    /// the blocks it nests.
    /// </summary>
    private static bool Holds(Transaction tr, ObjectId definition, ObjectId target, HashSet<ObjectId> seen)
    {
        if (definition == target) return true;
        if (definition.IsNull || !seen.Add(definition)) return false;
        foreach (ObjectId id in (BlockTableRecord)tr.GetObject(definition, OpenMode.ForRead))
            if (BlocksDrawnBy(tr.GetObject(id, OpenMode.ForRead)).Any(drawn => Holds(tr, drawn, target, seen)))
                return true;
        return false;
    }

    /// <summary>
    /// The block definitions an object draws through a pointer rather than holding: a reference's
    /// block (and its dynamic block), a dimension's own block and arrowheads, and a multileader's
    /// block content and arrowheads. A table is a block reference, so its block cells are covered.
    /// </summary>
    private static List<ObjectId> BlocksDrawnBy(DBObject item)
    {
        var ids = new List<ObjectId>();
        void Add(Func<ObjectId> read)
        {
            try { var id = read(); if (!id.IsNull) ids.Add(id); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { /* not set on this object */ }
        }
        switch (item)
        {
            case BlockReference reference:
                Add(() => reference.BlockTableRecord);
                if (reference.IsDynamicBlock) Add(() => reference.DynamicBlockTableRecord);
                break;
            case Dimension dimension:
                Add(() => dimension.DimBlockId);
                Add(() => dimension.Dimblk);
                Add(() => dimension.Dimblk1);
                Add(() => dimension.Dimblk2);
                Add(() => dimension.Dimldrblk);
                break;
            case MLeader leader:
                if (leader.ContentType == Autodesk.AutoCAD.DatabaseServices.ContentType.BlockContent) Add(() => leader.BlockContentId);
                Add(() => leader.ArrowSymbolId);
                foreach (int index in leader.GetLeaderIndexes())
                    foreach (int line in leader.GetLeaderLineIndexes(index))
                        Add(() => leader.GetArrowSymbolId(line));
                break;
        }
        return ids;
    }

    /// <summary>
    /// The draw order a block or space has stored, or null when it never stored one. Reading
    /// BlockTableRecord.DrawOrderTableId instead would create the table, which a read must not.
    /// </summary>
    private static DrawOrderTable? StoredDrawOrder(Transaction tr, BlockTableRecord btr)
    {
        if (btr.ExtensionDictionary.IsNull) return null;
        var dictionary = (DBDictionary)tr.GetObject(btr.ExtensionDictionary, OpenMode.ForRead);
        return dictionary.Contains("ACAD_SORTENTS")
            ? tr.GetObject(dictionary.GetAt("ACAD_SORTENTS"), OpenMode.ForRead) as DrawOrderTable
            : null;
    }

    // ---------------------------------------------------------------- create_wipeout

    private static object? CreateWipeout(AcadContext ctx, JsonElement a)
    {
        var db = ctx.Db;
        var tr = ctx.Tr;

        var hasPoints = Has(a, "points");
        var hasHandle = Has(a, "handle");
        if (hasPoints == hasHandle)
            throw new AcadMcpException("bad_argument", "Give the boundary as either 'points' or 'handle'.");

        List<OutlineVertex> outline;
        if (hasPoints)
        {
            outline = Vertices(a.GetProperty("points"), "points");
        }
        else
        {
            var source = tr.GetObject(Acad.ToObjectId(db, Args.Str(a, "handle")), OpenMode.ForRead);
            // A tilted boundary looks different from above (a circle becomes an ellipse), and a
            // wipeout lies in world XY.
            var normal = source switch { Polyline p => p.Normal, Circle c => c.Normal, _ => Vector3d.ZAxis };
            if (Math.Abs(Math.Abs(normal.Z) - 1) > 1e-9)
                throw new AcadMcpException("not_supported",
                    "The boundary is not parallel to the world XY plane, and a wipeout made here is.",
                    "Give the boundary as 'points' in world coordinates instead.");
            outline = source switch
            {
                // World coordinates, not the polyline's own: a mirrored polyline (normal pointing
                // down) has its X axis reversed, and its arcs bulge the other way seen from above.
                Polyline { Closed: true } pl => Enumerable.Range(0, pl.NumberOfVertices)
                    .Select(i => new OutlineVertex(pl.GetPoint3dAt(i).X, pl.GetPoint3dAt(i).Y,
                        pl.Normal.Z < 0 ? -pl.GetBulgeAt(i) : pl.GetBulgeAt(i))).ToList(),
                Circle c => [new OutlineVertex(c.Center.X - c.Radius, c.Center.Y, 1), new OutlineVertex(c.Center.X + c.Radius, c.Center.Y, 1)],
                _ => throw new AcadMcpException("wrong_type", "'handle' must be a closed polyline or a circle."),
            };
        }
        if (outline.Count < 2)
            throw new AcadMcpException("bad_argument", "A wipeout boundary needs at least 3 corners, or 2 vertices joined by arcs.");

        var size = Math.Max(Math.Max(outline.Max(p => p.X) - outline.Min(p => p.X), outline.Max(p => p.Y) - outline.Min(p => p.Y)), 1e-6);
        var tolerance = Args.DblOpt(a, "tolerance", size / 5000);
        if (tolerance <= 0) throw new AcadMcpException("bad_argument", "'tolerance' must be greater than 0.");

        var blockName = Args.StrOpt(a, "block");
        var layer = Args.StrOpt(a, "layer");
        var placement = Args.StrOpt(a, "order");
        if (placement is not (null or "front" or "back"))
            throw new AcadMcpException("bad_argument", "'order' must be 'front' or 'back'.", "Use set_draw_order to place it above or below one entity.");

        BlockTableRecord owner;
        if (blockName is null)
        {
            owner = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
        }
        else
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (!bt.Has(blockName)) throw new AcadMcpException("not_found", $"No block named '{blockName}'.");
            owner = (BlockTableRecord)tr.GetObject(bt[blockName], OpenMode.ForWrite);
        }
        if (layer is not null)
        {
            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!layers.Has(layer)) throw new AcadMcpException("not_found", $"No layer named '{layer}'.");
        }

        var inBlock = !owner.IsLayout;
        var id = AddWipeout(db, tr, owner, outline, tolerance, w =>
        {
            if (inBlock && layer is null) ByBlock(db, w);
            else if (layer is not null) w.Layer = layer;
        });

        if (placement is not null)
        {
            var table = (DrawOrderTable)tr.GetObject(owner.DrawOrderTableId, OpenMode.ForWrite);
            var one = new ObjectIdCollection { id };
            if (placement == "back") table.MoveToBottom(one); else table.MoveToTop(one);
        }

        var wipeout = (Entity)tr.GetObject(id, OpenMode.ForRead);
        return new
        {
            handle = id.Handle.ToString(),
            owner = owner.Name,
            layer = wipeout.Layer,
            corners = BlockGeometry.Facet(outline, tolerance).Count,
            wipeoutFrame = WipeoutFrame(db),
            wipeoutFrameNote = WipeoutFrameNote(db),
        };
    }

    // ---------------------------------------------------------------- set_draw_order

    private static object? SetDrawOrder(AcadContext ctx, JsonElement a)
    {
        var db = ctx.Db;
        var tr = ctx.Tr;

        var handles = Args.StrArray(a, "handles");
        if (handles.Length == 0) throw new AcadMcpException("bad_argument", "'handles' is empty.");
        var order = Args.Str(a, "order");

        var ids = new ObjectIdCollection();
        var owner = ObjectId.Null;
        foreach (var handle in handles)
        {
            var id = Acad.ToObjectId(db, handle);
            if (tr.GetObject(id, OpenMode.ForRead) is not Entity entity)
                throw new AcadMcpException("wrong_type", $"'{handle}' is not a drawing entity.");
            if (owner.IsNull) owner = entity.OwnerId;
            else if (entity.OwnerId != owner)
                throw new AcadMcpException("bad_argument", "The handles are not all in the same block or space.");
            if (ids.Contains(id)) throw new AcadMcpException("bad_argument", $"'{handle}' is listed twice.");
            ids.Add(id);
        }

        var reference = ObjectId.Null;
        if (order is "above" or "below")
        {
            reference = Acad.ToObjectId(db, Args.Str(a, "reference"));
            if (tr.GetObject(reference, OpenMode.ForRead) is not Entity target || target.OwnerId != owner)
                throw new AcadMcpException("bad_argument", "'reference' must be an entity in the same block or space as the handles.");
            if (ids.Contains(reference))
                throw new AcadMcpException("bad_argument", "'reference' is also in 'handles'.");
        }

        // For write: a block or space that never stored an order gets its table made here.
        var btr = (BlockTableRecord)tr.GetObject(owner, OpenMode.ForWrite);
        var table = (DrawOrderTable)tr.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite);
        switch (order)
        {
            case "front": table.MoveToTop(ids); break;
            case "back": table.MoveToBottom(ids); break;
            case "above": table.MoveAbove(ids, reference); break;
            case "below": table.MoveBelow(ids, reference); break;
            case "sequence": table.SetRelativeDrawOrder(ids); break;
            default:
                throw new AcadMcpException("bad_argument", "'order' must be front, back, above, below or sequence.");
        }

        using var full = table.GetFullDrawOrder(0);
        var listed = full.Cast<ObjectId>().Take(500).Select(id => id.Handle.ToString()).ToList();
        return new { owner = btr.Name, moved = ids.Count, count = full.Count, backToFront = listed, truncated = full.Count > listed.Count };
    }

    // ---------------------------------------------------------------- check_block

    private sealed record Piece(Curve Curve, string Handle, int Rank, Extents3d Box);

    private static object? CheckBlock(AcadContext ctx, JsonElement a)
    {
        var db = ctx.Db;
        var tr = ctx.Tr;

        var name = Args.Str(a, "name");
        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        if (!bt.Has(name)) throw new AcadMcpException("not_found", $"No block named '{name}'.");
        var btr = (BlockTableRecord)tr.GetObject(bt[name], OpenMode.ForRead);
        var max = Math.Clamp(Args.IntOpt(a, "maxResults", MaxListed), 1, 500);

        // Back to front, as stored. The table is looked up rather than asked for: asking makes
        // one for a block that never stored an order, and this tool only reads.
        var ordered = new List<ObjectId>();
        if (StoredDrawOrder(tr, btr) is { } stored)
            using (var full = stored.GetFullDrawOrder(0))
                ordered.AddRange(full.Cast<ObjectId>());
        var rank = new Dictionary<ObjectId, int>();
        for (var i = 0; i < ordered.Count; i++) rank[ordered[i]] = i;
        foreach (ObjectId id in btr) if (!rank.ContainsKey(id)) { rank[id] = ordered.Count; ordered.Add(id); }

        var extents = ExtentsOf(tr, btr);
        var size = extents is { } e ? Math.Max(Math.Max(e.MaxPoint.X - e.MinPoint.X, e.MaxPoint.Y - e.MinPoint.Y), 1e-6) : 1;
        var touch = Args.DblOpt(a, "tolerance", size * 1e-6);
        var gap = Args.DblOpt(a, "gap", size / 200);
        if (touch <= 0 || gap <= touch) throw new AcadMcpException("bad_argument", "'tolerance' must be above 0 and 'gap' above it.");

        var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var offLayer = new List<string>();
        var notByBlock = new List<string>();
        var pieces = new List<Piece>();
        var masks = new List<(List<(double X, double Y)> Polygon, int Rank, string Handle, Extents3d Box)>();
        var segments = new List<Segment2>();
        var segmentOwner = new List<string>();
        var points = new List<(double X, double Y)>();
        var sequence = new System.Text.StringBuilder();
        int lineCount = 0, arcCount = 0, zeroLength = 0, threeD = 0, nested = 0, topLinework = -1, topMask = -1;

        foreach (var id in ordered)
        {
            if (tr.GetObject(id, OpenMode.ForRead) is not Entity entity) continue;
            var kind = entity.GetType().Name;
            types[kind] = types.GetValueOrDefault(kind) + 1;
            var handle = entity.Handle.ToString();

            if (entity is not AttributeDefinition)
            {
                if (!string.Equals(entity.Layer, "0", StringComparison.Ordinal)) offLayer.Add(handle);
                else if (!entity.Color.IsByBlock
                      || !string.Equals(entity.Linetype, "ByBlock", StringComparison.OrdinalIgnoreCase)
                      || entity.LineWeight != LineWeight.ByBlock) notByBlock.Add(handle);
            }

            if (sequence.Length < 400) sequence.Append(entity is Wipeout ? 'W' : entity is Curve ? '-' : entity is BlockReference ? 'B' : 'o');

            switch (entity)
            {
                case Wipeout wipeout:
                    var polygon = MaskPolygon(wipeout);
                    if (polygon.Count >= 3 && Bounds(wipeout) is { } maskBox) masks.Add((polygon, rank[id], handle, maskBox));
                    topMask = rank[id];
                    break;
                case BlockReference: nested++; break;
                case Solid3d or Autodesk.AutoCAD.DatabaseServices.Surface or Region or Body or SubDMesh or PolyFaceMesh or PolygonMesh: threeD++; break;
                case Curve curve:
                    topLinework = rank[id];
                    if (Bounds(curve) is not { } box) break;
                    pieces.Add(new Piece(curve, handle, rank[id], box));
                    Collect(curve, pieces.Count - 1);
                    break;
            }
        }

        void Collect(Curve curve, int owner)
        {
            void Straight(Point3d p, Point3d q)
            {
                if (p.DistanceTo(q) <= touch) { zeroLength++; return; }
                lineCount++;
                segments.Add(new Segment2(owner, p.X, p.Y, q.X, q.Y));
            }
            void Bent(Point3d p, Point3d q, Point3d centre, double radius, double sweep)
            {
                if (p.DistanceTo(q) <= touch && Math.Abs(sweep) < Math.PI) { zeroLength++; return; }
                arcCount++;
                // Cut so every piece is under half a turn, which is what Segment2 asks of an arc piece.
                var n = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2)));
                var start = Math.Atan2(p.Y - centre.Y, p.X - centre.X);
                var from = p;
                for (var k = 1; k <= n; k++)
                {
                    var angle = start + sweep * k / n;
                    var to = k == n ? q : new Point3d(centre.X + radius * Math.Cos(angle), centre.Y + radius * Math.Sin(angle), 0);
                    segments.Add(new Segment2(owner, from.X, from.Y, to.X, to.Y, centre.X, centre.Y, radius));
                    from = to;
                }
            }

            switch (curve)
            {
                case Line line:
                    Straight(line.StartPoint, line.EndPoint);
                    points.Add((line.StartPoint.X, line.StartPoint.Y)); points.Add((line.EndPoint.X, line.EndPoint.Y));
                    break;
                case Polyline pl:
                    var count = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                    for (var i = 0; i < pl.NumberOfVertices; i++) points.Add((pl.GetPoint3dAt(i).X, pl.GetPoint3dAt(i).Y));
                    // A bulge is counter-clockwise seen along the polyline's own normal, so one
                    // on a mirrored polyline (normal pointing down) turns the other way from above.
                    var turn = pl.Normal.Z < 0 ? -1 : 1;
                    for (var i = 0; i < count; i++)
                    {
                        var p = pl.GetPoint3dAt(i); var q = pl.GetPoint3dAt((i + 1) % pl.NumberOfVertices);
                        var bulge = pl.GetBulgeAt(i);
                        if (Math.Abs(bulge) < 1e-12) { Straight(p, q); continue; }
                        var arc = pl.GetArcSegmentAt(i);
                        Bent(p, q, arc.Center, arc.Radius, turn * 4 * Math.Atan(bulge));
                    }
                    break;
                case Arc arc:
                    Bent(arc.StartPoint, arc.EndPoint, arc.Center, arc.Radius, arc.TotalAngle * (arc.Normal.Z < 0 ? -1 : 1));
                    points.Add((arc.StartPoint.X, arc.StartPoint.Y)); points.Add((arc.EndPoint.X, arc.EndPoint.Y));
                    break;
                case Circle circle:
                    var east = new Point3d(circle.Center.X + circle.Radius, circle.Center.Y, 0);
                    Bent(east, east, circle.Center, circle.Radius, 2 * Math.PI);
                    points.Add((circle.Center.X, circle.Center.Y));
                    break;
            }
        }

        var issues = new List<string>();

        // ---- conventions
        if (offLayer.Count > 0) issues.Add($"Entities not on layer 0: {offLayer.Count}. They will not follow the layer the block is inserted on.");
        if (notByBlock.Count > 0) issues.Add($"Entities with a fixed colour, linetype or lineweight instead of ByBlock: {notByBlock.Count}.");
        if (btr.Units == UnitsValue.Undefined) issues.Add("The block has no units, so it will not scale when inserted into a drawing with other units.");
        if (string.IsNullOrWhiteSpace(btr.Comments)) issues.Add("The block has no description.");
        var freeform = types.Where(t => t.Key is "Spline" or "Ellipse").Sum(t => t.Value);
        if (freeform > 0) issues.Add($"Splines or ellipses: {freeform}. Construct the shape from lines and circular arcs unless nothing else fits it.");
        if (zeroLength > 0) issues.Add($"Zero-length pieces: {zeroLength}.");

        // ---- crossings, and ends that stop short
        var tested = pieces.Take(MaxCurvesTested).ToList();
        var crossings = new List<object>();
        int crossingCount = 0, maskedCount = 0, pairs = 0;
        var step = size * 2e-4;
        var under = Math.Max(touch, size / 2000);   // wider than the default mask tolerance, so an arc edge counts as covered
        for (var i = 0; i < tested.Count; i++)
            for (var j = i + 1; j < tested.Count; j++)
            {
                var first = tested[i]; var second = tested[j];
                if (!Overlap(first.Box, second.Box, touch)) continue;
                pairs++;
                using var hits = new Point3dCollection();
                try { first.Curve.IntersectWith(second.Curve, Intersect.OnBothOperands, hits, IntPtr.Zero, IntPtr.Zero); }
                catch (Autodesk.AutoCAD.Runtime.Exception) { continue; }
                foreach (Point3d hit in hits)
                {
                    if (!PassesThrough(first.Curve, second.Curve, hit, step) || !PassesThrough(second.Curve, first.Curve, hit, step)) continue;
                    var below = Math.Min(first.Rank, second.Rank);
                    if (masks.Any(m => m.Rank > below && BlockGeometry.Covers(m.Polygon, hit.X, hit.Y, under))) { maskedCount++; continue; }
                    crossingCount++;
                    if (crossings.Count < max) crossings.Add(new { a = first.Handle, b = second.Handle, at = new[] { R(hit.X), R(hit.Y) } });
                }
            }
        if (crossingCount > 0)
            issues.Add($"Unmasked crossings: {crossingCount}. Linework crosses other linework with no mask above to hide it, so a part runs under or through its neighbour. Stop it at the neighbour, or mask the part in front.");

        var nearMisses = new List<object>();
        int nearCount = 0, freeEnds = 0;
        foreach (var piece in tested)
        {
            if (piece.Curve.Closed) continue;
            Point3d[] ends;
            try { ends = [piece.Curve.StartPoint, piece.Curve.EndPoint]; } catch (Autodesk.AutoCAD.Runtime.Exception) { continue; }
            foreach (var end in ends)
            {
                var best = double.MaxValue; string? nearest = null;
                foreach (var other in tested)
                {
                    if (ReferenceEquals(other, piece) || !Near(other.Box, end, gap)) continue;
                    double d;
                    try { d = other.Curve.GetClosestPointTo(end, false).DistanceTo(end); } catch (Autodesk.AutoCAD.Runtime.Exception) { continue; }
                    if (d < best) { best = d; nearest = other.Handle; }
                    if (best <= touch) break;
                }
                if (best <= touch) continue;
                if (best > gap) { freeEnds++; continue; }
                nearCount++;
                if (nearMisses.Count < max) nearMisses.Add(new { end = piece.Handle, near = nearest, at = new[] { R(end.X), R(end.Y) }, distance = R(best) });
            }
        }
        if (nearCount > 0) issues.Add($"Ends that stop short of the line they should meet (by less than {R(gap)}): {nearCount}.");

        // ---- drawn twice
        var doubled = new List<object>();
        var doubledCount = 0;
        var straight = segments.Where(s => s.Radius == 0).ToList();
        foreach (var hit in DraftingChecks.ParallelOverlaps(straight, touch * 10, Math.Max(gap / 10, touch * 100)))
        {
            var first = straight[hit.A]; var second = straight[hit.B];
            if (first.Owner == second.Owner) continue;
            doubledCount++;
            if (doubled.Count < max)
                doubled.Add(new { a = pieces[first.Owner].Handle, b = pieces[second.Owner].Handle, at = new[] { R(first.X1), R(first.Y1) }, overlap = R(hit.Overlap) });
        }
        // Arcs and circles: two pieces on one circle are drawn twice along the length they
        // share. A circle is held as four pieces, so the lengths are added up per pair of
        // entities and reported once, not once per piece.
        var bent = segments.Where(s => s.Radius > 0).Take(2000).ToList();
        var shared = new Dictionary<(int A, int B, int Circle), (double Length, double X, double Y)>();
        var circlesSeen = new List<Segment2>();
        for (var i = 0; i < bent.Count; i++)
            for (var j = i + 1; j < bent.Count; j++)
            {
                var first = bent[i]; var second = bent[j];
                if (first.Owner == second.Owner || !SameCircle(first, second)) continue;
                var length = BlockGeometry.ArcOverlap(first, second);
                if (length <= 0) continue;

                var circle = circlesSeen.FindIndex(c => SameCircle(c, first));
                if (circle < 0) { circlesSeen.Add(first); circle = circlesSeen.Count - 1; }
                var key = (Math.Min(first.Owner, second.Owner), Math.Max(first.Owner, second.Owner), circle);
                var (mx, my) = Middle(first);
                shared[key] = shared.TryGetValue(key, out var soFar) ? (soFar.Length + length, soFar.X, soFar.Y) : (length, mx, my);
            }
        foreach (var (key, hit) in shared)
        {
            if (hit.Length < Math.Max(gap / 10, touch * 100)) continue;
            doubledCount++;
            if (doubled.Count < max)
                doubled.Add(new { a = pieces[key.A].Handle, b = pieces[key.B].Handle, at = new[] { R(hit.X), R(hit.Y) }, overlap = R(hit.Length) });
        }

        bool SameCircle(Segment2 p, Segment2 q) =>
            Math.Abs(p.Radius - q.Radius) <= touch * 10 && Math.Abs(p.Cx - q.Cx) <= touch * 10 && Math.Abs(p.Cy - q.Cy) <= touch * 10;
        if (doubledCount > 0) issues.Add($"Edges drawn twice: {doubledCount}. A line, arc or circle lies along another one. Draw an edge two parts share once.");

        // ---- masks
        if (masks.Count > 0)
        {
            if (topMask > topLinework && topLinework >= 0)
                issues.Add("A wipeout is drawn above all the linework, so it hides lines instead of sitting behind its own shape. Store the order with set_draw_order.");
            if (extents is { } all && pieces.Count(p => p.Curve.Closed) > 1)
            {
                var whole = (all.MaxPoint.X - all.MinPoint.X) * (all.MaxPoint.Y - all.MinPoint.Y);
                if (whole > 0 && masks.Any(m => BlockGeometry.Area(m.Polygon) >= whole * 0.97))
                    issues.Add("One wipeout covers the whole block. Mask each shape that is in front of another, so the openings between parts stay see-through.");
            }
        }

        var unmirrored = BlockGeometry.Unmirrored(points, 0, size * 1e-5);
        return new
        {
            name = btr.Name,
            handle = btr.Handle.ToString(),
            clean = issues.Count == 0,
            issues,
            units = btr.Units.ToString(),
            description = btr.Comments,
            explodable = btr.Explodable,
            isDynamic = btr.IsDynamicBlock,
            extents = extents is { } b ? Box(b) : null,
            counts = new
            {
                entities = ordered.Count,
                byType = types,
                lineSegments = lineCount,
                arcSegments = arcCount,
                wipeouts = masks.Count,
                nestedBlocks = nested,
                solidsAndSurfaces = threeD,
            },
            conventions = new { notOnLayer0 = offLayer.Take(max), notByBlock = notByBlock.Take(max) },
            crossings = new { unmasked = crossingCount, hiddenByMask = maskedCount, pairsTested = pairs, curvesNotTested = pieces.Count - tested.Count, where = crossings },
            nearMisses = new { count = nearCount, gap = R(gap), where = nearMisses },
            freeEnds,
            drawnTwice = new { count = doubledCount, where = doubled },
            drawOrder = new { backToFront = sequence.ToString(), key = "W wipeout, - line or curve, B block, o other" },
            symmetry = new { aboutBasePoint = unmirrored == 0 && points.Count > 0, unmirroredPoints = unmirrored, points = points.Count },
        };

        static (double X, double Y) Middle(Segment2 s)
        {
            double ax = s.X1 - s.Cx, ay = s.Y1 - s.Cy, bx = s.X2 - s.Cx, by = s.Y2 - s.Cy;
            double mx = ax + bx, my = ay + by, length = Math.Sqrt(mx * mx + my * my);
            return length < 1e-12 ? (s.X1, s.Y1) : (s.Cx + mx / length * s.Radius, s.Cy + my / length * s.Radius);
        }
    }

    /// <summary>
    /// Whether <paramref name="curve"/> goes from one side of <paramref name="other"/> to the
    /// other at <paramref name="at"/>, rather than ending on it, turning a corner on it or
    /// touching it at a tangent. Those are how parts are meant to meet; passing through is not.
    /// </summary>
    private static bool PassesThrough(Curve curve, Curve other, Point3d at, double step)
    {
        try
        {
            var on = curve.GetClosestPointTo(at, false);
            var distance = curve.GetDistAtPoint(on);
            var length = curve.GetDistanceAtParameter(curve.EndParam);
            if (length <= step * 2) return false;

            double before = distance - step, after = distance + step;
            if (curve.Closed)
            {
                if (before < 0) before += length;
                if (after > length) after -= length;
            }
            else if (before < 0 || after > length) return false;   // an end lands here: it meets, it does not cross

            var tangent = other.GetFirstDerivative(other.GetParameterAtPoint(other.GetClosestPointTo(at, false)));
            if (tangent.Length < 1e-12) return false;
            tangent = tangent.GetNormal();

            var a = curve.GetPointAtDist(before) - at;
            var b = curve.GetPointAtDist(after) - at;
            double sideA = tangent.X * a.Y - tangent.Y * a.X, sideB = tangent.X * b.Y - tangent.Y * b.X;
            var flat = step * 0.02;
            return (sideA > flat && sideB < -flat) || (sideA < -flat && sideB > flat);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- shared helpers

    private static bool Has(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    private static double R(double value) => Math.Round(value, 6);

    /// <summary>Appends a new entity to its owner, or disposes it: it never stays outside the database.</summary>
    private static ObjectId Append<T>(Transaction tr, BlockTableRecord owner, T entity, Action<T> setup) where T : Entity
    {
        try
        {
            entity.SetDatabaseDefaults(owner.Database);   // layer and linetype names resolve in this drawing
            setup(entity);
            var id = owner.AppendEntity(entity);
            tr.AddNewlyCreatedDBObject(entity, true);
            return id;
        }
        catch
        {
            entity.Dispose();
            throw;
        }
    }

    private static ObjectId AddWipeout(Database db, Transaction tr, BlockTableRecord owner, List<OutlineVertex> outline, double tolerance, Action<Wipeout> setup)
    {
        var polygon = BlockGeometry.Facet(outline, tolerance);
        if (polygon.Count < 3)
            throw new AcadMcpException("bad_argument", "A mask needs an outline that encloses an area.");

        var corners = new Point2dCollection();
        foreach (var (x, y) in polygon) corners.Add(new Point2d(x, y));
        corners.Add(new Point2d(polygon[0].X, polygon[0].Y));   // a wipeout boundary repeats its first corner

        return Append(tr, owner, new Wipeout(), w =>
        {
            w.SetFrom(corners, Vector3d.ZAxis);
            setup(w);
        });
    }

    /// <summary>Layer 0 and ByBlock everything: the reference then takes its looks from where it is inserted.</summary>
    private static void ByBlock(Database db, Entity entity)
    {
        entity.Layer = "0";
        entity.ColorIndex = 0;
        entity.Linetype = "ByBlock";
        entity.LineWeight = LineWeight.ByBlock;
        // Named plot styles only; a colour-dependent drawing has no plot style name to set.
        if (!db.PlotStyleMode) { try { entity.PlotStyleName = "ByBlock"; } catch (Autodesk.AutoCAD.Runtime.Exception) { } }
    }

    private static UnitsValue Units(string? text, UnitsValue fallback) => text?.Trim().ToLowerInvariant() switch
    {
        null or "" => fallback,
        "inches" or "inch" or "in" => UnitsValue.Inches,
        "feet" or "foot" or "ft" => UnitsValue.Feet,
        "millimeters" or "millimetres" or "mm" => UnitsValue.Millimeters,
        "centimeters" or "centimetres" or "cm" => UnitsValue.Centimeters,
        "meters" or "metres" or "m" => UnitsValue.Meters,
        "unitless" or "none" or "undefined" => UnitsValue.Undefined,
        _ => throw new AcadMcpException("bad_argument", $"'{text}' is not a unit this tool knows.",
            "Use inches, feet, millimeters, centimeters, meters or unitless."),
    };

    private static object? WipeoutFrame(Database db)
    {
        try { return Autodesk.AutoCAD.ApplicationServices.Core.Application.GetSystemVariable("WIPEOUTFRAME"); }
        catch (Autodesk.AutoCAD.Runtime.Exception) { return null; }
    }

    /// <summary>
    /// What to do about mask edges, when they show. A mask is a polygon: where its shape has an
    /// arc, its edge is short straight pieces, and with WIPEOUTFRAME 1 (AutoCAD's default) that
    /// edge is drawn and plotted along the true arc.
    /// </summary>
    private static string? WipeoutFrameNote(Database db) =>
        WipeoutFrame(db) is short and not 0 or int and not 0
            ? "Mask edges are showing. A mask is a polygon, so along an arc its edge is short straight "
              + "pieces drawn next to the true arc. Set WIPEOUTFRAME to 0 with set_system_variable to "
              + "hide mask edges on screen and in plots (2 shows them on screen only)."
            : null;

    private static Extents3d? Bounds(Entity entity)
    {
        try { return entity.GeometricExtents; }
        catch (Autodesk.AutoCAD.Runtime.Exception) { return null; }
    }

    private static Extents3d? ExtentsOf(Transaction tr, BlockTableRecord btr)
    {
        Extents3d? all = null;
        foreach (ObjectId id in btr)
        {
            if (tr.GetObject(id, OpenMode.ForRead) is not Entity entity || entity is AttributeDefinition { Invisible: true }) continue;
            if (Bounds(entity) is not { } box) continue;
            if (all is { } sum) { sum.AddExtents(box); all = sum; }
            else all = box;
        }
        return all;
    }

    private static object Box(Extents3d box) => new
    {
        min = new[] { R(box.MinPoint.X), R(box.MinPoint.Y), R(box.MinPoint.Z) },
        max = new[] { R(box.MaxPoint.X), R(box.MaxPoint.Y), R(box.MaxPoint.Z) },
        size = new[] { R(box.MaxPoint.X - box.MinPoint.X), R(box.MaxPoint.Y - box.MinPoint.Y), R(box.MaxPoint.Z - box.MinPoint.Z) },
    };

    private static bool Overlap(Extents3d a, Extents3d b, double slack) =>
        a.MinPoint.X <= b.MaxPoint.X + slack && b.MinPoint.X <= a.MaxPoint.X + slack &&
        a.MinPoint.Y <= b.MaxPoint.Y + slack && b.MinPoint.Y <= a.MaxPoint.Y + slack;

    private static bool Near(Extents3d box, Point3d p, double reach) =>
        p.X >= box.MinPoint.X - reach && p.X <= box.MaxPoint.X + reach &&
        p.Y >= box.MinPoint.Y - reach && p.Y <= box.MaxPoint.Y + reach;

    /// <summary>The wipeout's boundary in the block's coordinates; its box when the boundary cannot be read.</summary>
    private static List<(double X, double Y)> MaskPolygon(Wipeout wipeout)
    {
        var polygon = new List<(double X, double Y)>();
        try
        {
            using var corners = wipeout.GetVertices();
            foreach (Point3d corner in corners) polygon.Add((corner.X, corner.Y));
            if (polygon.Count > 1 && polygon[0] == polygon[^1]) polygon.RemoveAt(polygon.Count - 1);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception)
        {
            polygon.Clear();
        }
        if (polygon.Count < 3 && Bounds(wipeout) is { } box)
            polygon = [(box.MinPoint.X, box.MinPoint.Y), (box.MaxPoint.X, box.MinPoint.Y), (box.MaxPoint.X, box.MaxPoint.Y), (box.MinPoint.X, box.MaxPoint.Y)];
        return polygon;
    }
}
