using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Microsoft.Win32;
using Nodal.AcadMcp.Contracts;

namespace Nodal.AcadMcp.Addin.Tools;

/// <summary>
/// Autodesk Vehicle Tracking: an add-on that loads into AutoCAD, AutoCAD Architecture and
/// Civil 3D and draws swept paths, parking layouts and roundabouts as its own custom objects.
///
/// It has no public programming interface. Its objects are made by its own commands, which ask
/// for picks on screen and open dialogs, so these tools only read: whether it is installed and
/// loaded, which commands it registers, and which of its objects a drawing holds. Nothing here
/// names a Vehicle Tracking type; its objects are recognised by class name, so the tools work,
/// and answer "not loaded", in a session without it.
/// </summary>
internal static class VehicleTrackingTools
{
    private const string DemandLoadKey = "ATRA_AutoTrack";

    internal static void Register()
    {
        Router.Register("vehicle_tracking_status",
            "Whether Autodesk Vehicle Tracking is installed for this product and loaded in this "
          + "session, the commands it registers (global names: type one with a leading "
          + "underscore), and how many of its objects (swept paths, parking rows, junctions and "
          + "roundabouts, airport stands) a space holds, by class. Optional 'space': model (the "
          + "default) or current. Vehicle Tracking has no programming interface: its objects are made with its "
          + "own commands, which ask for picks on screen and open dialogs, so leave those to the "
          + "user and prepare the geometry they need (kerb lines, lane edges, parking outlines) "
          + "with the drawing tools. A Vehicle Tracking command typed through send_command that "
          + "opens a dialog answers blocked_by_dialog; clear it with dismiss_dialog. Read-only.",
            mutating: false,
            args => Acad.Read<object?>(ctx =>
            {
                var (loader, description, commands) = Registration();
                var modules = ProductSupport.VehicleTrackingModules();

                var (spaceId, space) = Space(ctx, args);
                var byClass = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var (_, name) in Objects(ctx, spaceId))
                    byClass[name] = byClass.GetValueOrDefault(name) + 1;

                return new
                {
                    installed = loader is not null,
                    loaded = modules.Count > 0,
                    product = ProductSupport.Product.Name,
                    description,
                    loader,
                    modules,
                    commandCount = commands.Count,
                    commands = commands.Take(120),
                    space,
                    objects = byClass.Values.Sum(),
                    objectsByClass = byClass,
                };
            }));

        Router.Register("list_vehicle_tracking_objects",
            "The Vehicle Tracking objects in a space: handle, class, layer and extents of each "
          + "swept path, parking row, junction or other object it drew. Optional: 'space' (model, "
          + "the default, or current), 'limit' (default 200, max 2000). They are custom objects: read them here, select or "
          + "move them like any entity, and edit them with Vehicle Tracking's own commands. "
          + "Read-only.",
            mutating: false,
            args => Acad.Read<object?>(ctx =>
            {
                var limit = Math.Clamp(Args.IntOpt(args, "limit", 200), 1, 2000);
                var (spaceId, space) = Space(ctx, args);
                var items = new List<object>();
                var total = 0;
                foreach (var (id, name) in Objects(ctx, spaceId))
                {
                    total++;
                    if (items.Count >= limit) continue;
                    if (ctx.Tr.GetObject(id, OpenMode.ForRead) is not Entity entity) continue;

                    double[]? min = null, max = null;
                    try
                    {
                        var box = entity.GeometricExtents;
                        min = [box.MinPoint.X, box.MinPoint.Y, box.MinPoint.Z];
                        max = [box.MaxPoint.X, box.MaxPoint.Y, box.MaxPoint.Z];
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { /* an object with nothing drawn yet */ }

                    items.Add(new
                    {
                        handle = entity.Handle.ToString(),
                        className = name,
                        isProxy = entity is ProxyEntity,
                        layer = entity.Layer,
                        min,
                        max,
                    });
                }
                return new { space, items, total, truncated = total > items.Count };
            }));
    }

    /// <summary>The space a call asked about: model space unless it says 'current'.</summary>
    private static (ObjectId Id, string Name) Space(AcadContext ctx, JsonElement args)
    {
        var wanted = Args.StrOpt(args, "space", "model") ?? "model";
        if (wanted.Equals("current", StringComparison.OrdinalIgnoreCase))
        {
            var id = ctx.Db.CurrentSpaceId;
            return (id, ((BlockTableRecord)ctx.Tr.GetObject(id, OpenMode.ForRead)).Name);
        }
        if (!wanted.Equals("model", StringComparison.OrdinalIgnoreCase))
            throw new AcadMcpException("bad_argument", "'space' must be model or current.");
        return (SymbolUtilityServices.GetBlockModelSpaceId(ctx.Db), "*Model_Space");
    }

    /// <summary>
    /// The Vehicle Tracking objects in one block table record, with the class each belongs to.
    /// A drawing opened without Vehicle Tracking holds them as proxies, which still carry the
    /// name of the class that made them.
    /// </summary>
    private static IEnumerable<(ObjectId Id, string ClassName)> Objects(AcadContext ctx, ObjectId spaceId)
    {
        var space = (BlockTableRecord)ctx.Tr.GetObject(spaceId, OpenMode.ForRead);
        foreach (ObjectId id in space)
        {
            var cls = id.ObjectClass;
            if (cls is null) continue;

            if (IsVehicleTracking(cls.Name) || IsVehicleTracking(cls.DxfName))
            {
                yield return (id, cls.Name);
                continue;
            }

            if (string.Equals(cls.DxfName, "ACAD_PROXY_ENTITY", StringComparison.OrdinalIgnoreCase)
                && ctx.Tr.GetObject(id, OpenMode.ForRead) is ProxyEntity proxy
                && (IsVehicleTracking(proxy.OriginalClassName) || IsVehicleTracking(proxy.OriginalDxfName)))
                yield return (id, proxy.OriginalClassName);
        }
    }

    private static bool IsVehicleTracking(string? name) =>
        !string.IsNullOrEmpty(name)
        && (name.StartsWith("atra", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AutoTrack", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Vehicle Tracking's demand-load entry for this product: the module AutoCAD loads, its
    /// description and the commands it registers. All null or empty when it is not installed.
    /// </summary>
    private static (string? Loader, string? Description, List<string> Commands) Registration()
    {
        var commands = new List<string>();
        try
        {
            var root = HostApplicationServices.Current.MachineRegistryProductRootKey;
            var id = AcadProduct.ProductId(root);
            if (root is null || id is null) return (null, null, commands);

            // The entry sits under the product key without its language suffix (ACAD-A100, not ACAD-A100:409).
            var withoutLanguage = root[..root.LastIndexOf('\\')] + "\\" + id;
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                foreach (var product in new[] { withoutLanguage, root })
                {
                    using var key = hive.OpenSubKey($@"{product}\Applications\{DemandLoadKey}");
                    if (key is null) continue;

                    using (var list = key.OpenSubKey("Commands"))
                        if (list is not null)
                            // Each value is one command: its name is the global command name (the one
                            // that works in every language, typed with a leading underscore).
                            foreach (var name in list.GetValueNames())
                                if (name.Length > 0) commands.Add(name);
                    commands.Sort(StringComparer.OrdinalIgnoreCase);
                    return (key.GetValue("LOADER") as string, key.GetValue("DESCRIPTION") as string, commands);
                }
        }
        catch (System.Exception)
        {
            // The registry only says whether it is installed; a refusal reads as "not installed".
        }
        return (null, null, commands);
    }
}
