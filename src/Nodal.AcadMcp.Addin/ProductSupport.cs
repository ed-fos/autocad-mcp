using System.Diagnostics;
using Autodesk.AutoCAD.DatabaseServices;
using Microsoft.Win32;
using Nodal.AcadMcp.Contracts;

namespace Nodal.AcadMcp.Addin;

/// <summary>
/// Which AutoCAD-based product this session is, and which optional parts of it are loaded:
/// Civil 3D's API, and the Vehicle Tracking add-on.
///
/// Like <see cref="AcaSupport"/>, nothing here names a type from an optional assembly, so it is
/// safe to call in any product.
/// </summary>
internal static class ProductSupport
{
    private static (string Kind, string Name, string? Id)? _product;
    private static bool _civil;

    /// <summary>The product, worked out once from the session's registry key. Main thread on first use.</summary>
    internal static (string Kind, string Name, string? Id) Product => _product ??= Detect();

    private static (string Kind, string Name, string? Id) Detect()
    {
        string? key = null;
        try { key = HostApplicationServices.Current.MachineRegistryProductRootKey; }
        catch { /* fall through to "other" */ }

        var kind = AcadProduct.Kind(key);
        string? name = null;
        try
        {
            if (!string.IsNullOrEmpty(key))
            {
                using var product = Registry.LocalMachine.OpenSubKey(key);
                name = product?.GetValue("ProductName") as string;
            }
        }
        catch { /* the registry is only asked for a nicer name */ }

        return (kind, string.IsNullOrWhiteSpace(name) ? AcadProduct.DisplayName(kind) : name!, AcadProduct.ProductId(key));
    }

    /// <summary>
    /// Whether Civil 3D's managed API is in this process. Only a yes is remembered: Civil 3D
    /// loads its modules after the add-in, so an early no can turn into a yes.
    /// </summary>
    internal static bool CivilAvailable
    {
        get
        {
            if (_civil) return true;
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    if (string.Equals(assembly.GetName().Name, "AeccDbMgd", StringComparison.OrdinalIgnoreCase))
                        return _civil = true;
            }
            catch { /* treated as not loaded */ }
            return false;
        }
    }

    internal static void RequireCivil()
    {
        if (!CivilAvailable)
            throw new AcadMcpException("civil_unavailable",
                "Civil 3D is not loaded in this session.",
                "Start Civil 3D (acad.exe with /product C3D, or its Start menu entry) to use the civil tools.");
    }

    /// <summary>
    /// The Vehicle Tracking modules loaded into this process, by file name. Vehicle Tracking is
    /// an add-on that loads into AutoCAD, AutoCAD Architecture and Civil 3D alike.
    /// </summary>
    internal static List<string> VehicleTrackingModules()
    {
        var found = new List<string>();
        try
        {
            foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
            {
                var name = module.ModuleName;
                if (name is null) continue;
                if (name.StartsWith("atra", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("atrc", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("adskVehicleTracking", StringComparison.OrdinalIgnoreCase))
                    found.Add(name);
            }
        }
        catch { /* enumerating modules can be refused; report none */ }
        return found;
    }
}
