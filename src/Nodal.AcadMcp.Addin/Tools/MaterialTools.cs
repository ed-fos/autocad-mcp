using System.Text.Json;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.GraphicsInterface;

namespace Nodal.AcadMcp.Addin.Tools;

/// <summary>
/// Render materials: the colour and transparency a 3D solid shows in the shaded and realistic
/// visual styles. Not AutoCAD Architecture's Material Definitions, which are a separate style
/// that assigns hatches and section graphics to building components.
///
/// A material made in code needs more than a diffuse colour. One with only its diffuse channel
/// set takes the default ambient and specular, and shades darker or greyer than the colour
/// asked for; a see-through one needs its opacity channel switched on as well as given a value.
/// create_material sets all of it, so the colour that comes out is the colour that went in.
/// </summary>
internal static class MaterialTools
{
    private static readonly string[] BuiltIn = ["ByLayer", "ByBlock", "Global"];

    internal static void Register()
    {
        Router.Register("list_materials",
            "The render materials in the drawing: name, handle, colour ([r,g,b], or null when "
          + "the material takes the object's own colour), opacity (1 opaque, 0 clear) and "
          + "description. ByLayer, ByBlock and Global are always there. Read-only.",
            mutating: false,
            args => Acad.Read<object?>(ctx =>
            {
                var materials = (DBDictionary)ctx.Tr.GetObject(ctx.Db.MaterialDictionaryId, OpenMode.ForRead);
                var items = new List<object>();
                foreach (DBDictionaryEntry entry in materials)
                    if (ctx.Tr.GetObject(entry.Value, OpenMode.ForRead) is Material material)
                        items.Add(Describe(material));
                return new { count = items.Count, materials = items };
            }));

        Router.Register("create_material",
            "Make a plain coloured render material, or update one. It shows in the Shaded, "
          + "Realistic and Conceptual visual styles, not in 2D Wireframe. Required: 'name' and "
          + "'color' ([r,g,b], 0 to 255). Optional: 'opacity' (0 to 1, default 1; glass is "
          + "about 0.3), 'gloss' (0 to 1, default 0.2: how tight the highlight is), "
          + "'description', 'replace' (default false: an existing name is an error; true "
          + "updates it, and everything using it follows). The diffuse, ambient and specular "
          + "channels are all set, so the object shades in the colour given. Assign it with "
          + "set_material. Not AutoCAD Architecture's Material Definitions (hatches and "
          + "section graphics by component), which are a separate style. One undo step.",
            mutating: true,
            args => Acad.Write<object?>(ctx => Create(ctx, args)));

        Router.Register("set_material",
            "Assign a render material to entities. Required: 'handles' and 'material' (a name "
          + "from list_materials; ByLayer, ByBlock or Global to clear an assignment). Assign "
          + "after the last boolean_solids on a solid, then check: a solid rebuilt by a "
          + "boolean can come back as ByLayer. Returns how many were changed. One undo step.",
            mutating: true,
            args => Acad.Write<object?>(ctx =>
            {
                var handles = Args.StrArray(args, "handles");
                if (handles.Length == 0) throw new AcadMcpException("bad_argument", "'handles' is empty.");
                var wanted = Args.Str(args, "material");

                var materials = (DBDictionary)ctx.Tr.GetObject(ctx.Db.MaterialDictionaryId, OpenMode.ForRead);
                var name = BuiltIn.FirstOrDefault(b => string.Equals(b, wanted, StringComparison.OrdinalIgnoreCase))
                    ?? (materials.Contains(wanted) ? wanted : null)
                    ?? throw new AcadMcpException("not_found", $"No material named '{wanted}'.",
                        "Call list_materials, or make it with create_material.");

                // Open every entity before changing any, so a bad handle changes nothing.
                var entities = new List<Entity>();
                foreach (var handle in handles)
                {
                    if (ctx.Tr.GetObject(Acad.ToObjectId(ctx.Db, handle), OpenMode.ForWrite) is not Entity entity)
                        throw new AcadMcpException("wrong_type", $"'{handle}' is not a drawing entity.");
                    entities.Add(entity);
                }
                foreach (var entity in entities) entity.Material = name;

                return new { material = name, changed = entities.Count };
            }));
    }

    private static object? Create(AcadContext ctx, JsonElement a)
    {
        var name = Args.Str(a, "name").Trim();
        if (name.Length == 0) throw new AcadMcpException("bad_argument", "'name' is empty.");
        if (BuiltIn.Any(b => string.Equals(b, name, StringComparison.OrdinalIgnoreCase)))
            throw new AcadMcpException("bad_argument", $"'{name}' is a built-in material and cannot be redefined.");

        if (!a.TryGetProperty("color", out var colorValue))
            throw new AcadMcpException("bad_argument", "'color' is required: [r, g, b], each 0 to 255.");
        var rgb = Args.Numbers(colorValue, "color");
        if (rgb.Length != 3 || rgb.Any(c => c is < 0 or > 255))
            throw new AcadMcpException("bad_argument", "'color' must be [r, g, b], each 0 to 255.");

        var opacity = Args.DblOpt(a, "opacity", 1);
        var gloss = Args.DblOpt(a, "gloss", 0.2);
        if (opacity is < 0 or > 1) throw new AcadMcpException("bad_argument", "'opacity' must be between 0 and 1.");
        if (gloss is < 0 or > 1) throw new AcadMcpException("bad_argument", "'gloss' must be between 0 and 1.");
        var description = Args.StrOpt(a, "description");
        var replace = Args.BoolOpt(a, "replace", false);

        var materials = (DBDictionary)ctx.Tr.GetObject(ctx.Db.MaterialDictionaryId, OpenMode.ForRead);
        Material material;
        var updated = false;
        if (materials.Contains(name))
        {
            if (!replace)
                throw new AcadMcpException("exists", $"A material named '{name}' already exists.",
                    "Pass replace:true to update it, or choose another name.");
            material = (Material)ctx.Tr.GetObject(materials.GetAt(name), OpenMode.ForWrite);
            updated = true;
        }
        else
        {
            materials.UpgradeOpen();
            material = new Material { Name = name };
            try
            {
                materials.SetAt(name, material);
                ctx.Tr.AddNewlyCreatedDBObject(material, true);
            }
            catch
            {
                material.Dispose();
                throw;
            }
        }

        var colour = new EntityColor((byte)Math.Round(rgb[0]), (byte)Math.Round(rgb[1]), (byte)Math.Round(rgb[2]));
        using var noMap = new MaterialMap(Source.Scene, null, 0.0, new Mapper());
        using var own = new MaterialColor(Method.Override, 1.0, colour);
        using var white = new MaterialColor(Method.Override, 1.0, new EntityColor(255, 255, 255));

        material.Diffuse = new MaterialDiffuseComponent(own, noMap);
        material.Ambient = own;
        material.Specular = new MaterialSpecularComponent(white, noMap, gloss);

        var channels = ChannelFlags.UseDiffuse;
        if (opacity < 1)
        {
            material.Opacity = new MaterialOpacityComponent(opacity, noMap);
            channels |= ChannelFlags.UseOpacity;
        }
        else if (updated)
        {
            material.Opacity = new MaterialOpacityComponent(1.0, noMap);
        }
        material.ChannelFlags = channels;
        if (description is not null) material.Description = description;

        return new
        {
            name,
            handle = material.Handle.ToString(),
            updated,
            color = new[] { (int)colour.Red, colour.Green, colour.Blue },
            opacity,
            gloss,
            next = "Assign it with set_material; view it in a shaded visual style.",
        };
    }

    private static object Describe(Material material)
    {
        int[]? colour = null;
        double? opacity = null;
        try
        {
            using var diffuse = material.Diffuse.Color;
            if (diffuse.Method == Method.Override)
                colour = [diffuse.Color.Red, diffuse.Color.Green, diffuse.Color.Blue];
        }
        catch (Autodesk.AutoCAD.Runtime.Exception) { }
        try { opacity = Math.Round(material.Opacity.Percentage, 4); }
        catch (Autodesk.AutoCAD.Runtime.Exception) { }

        return new
        {
            name = material.Name,
            handle = material.Handle.ToString(),
            color = colour,
            opacity,
            description = string.IsNullOrEmpty(material.Description) ? null : material.Description,
        };
    }
}
