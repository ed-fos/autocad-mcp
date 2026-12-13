namespace Nodal.AcadMcp.Contracts;

/// <summary>
/// Which AutoCAD-based product a session is. AutoCAD, AutoCAD Architecture, Civil 3D and the
/// other toolsets are the same acad.exe started with a different product id, and the PRODUCT
/// system variable says "AutoCAD" in all of them. The product id is the reliable signal: it is
/// the last part of the registry key the session keeps its settings under, such as
/// SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A100:409, whose final two digits name the product.
/// </summary>
public static class AcadProduct
{
    public const string AutoCAD = "autocad";
    public const string Architecture = "architecture";
    public const string Civil3D = "civil3d";
    public const string Map3D = "map3d";
    public const string Mechanical = "mechanical";
    public const string Mep = "mep";
    public const string Electrical = "electrical";
    public const string Plant3D = "plant3d";
    public const string Other = "other";

    /// <summary>
    /// The product id in a registry product key ("ACAD-A100" from "...\ACAD-A100:409"), or null
    /// when the key does not carry one.
    /// </summary>
    public static string? ProductId(string? registryKey)
    {
        if (string.IsNullOrWhiteSpace(registryKey)) return null;
        var last = registryKey.TrimEnd('\\');
        var slash = last.LastIndexOf('\\');
        if (slash >= 0) last = last[(slash + 1)..];
        var colon = last.IndexOf(':');
        if (colon >= 0) last = last[..colon];
        return last.StartsWith("ACAD-", StringComparison.OrdinalIgnoreCase) && last.Length >= 7 ? last.ToUpperInvariant() : null;
    }

    /// <summary>The product a registry product key belongs to, as one of this class's constants.</summary>
    public static string Kind(string? registryKey)
    {
        var id = ProductId(registryKey);
        if (id is null) return Other;
        return id[^2..] switch
        {
            "00" => Civil3D,
            "01" => AutoCAD,
            "02" => Map3D,
            "04" => Architecture,
            "05" => Mechanical,
            "06" => Mep,
            "07" => Electrical,
            "17" => Plant3D,
            _ => Other,
        };
    }

    /// <summary>A name to show for the product when the registry does not supply one.</summary>
    public static string DisplayName(string kind) => kind switch
    {
        AutoCAD => "AutoCAD",
        Architecture => "AutoCAD Architecture",
        Civil3D => "Civil 3D",
        Map3D => "AutoCAD Map 3D",
        Mechanical => "AutoCAD Mechanical",
        Mep => "AutoCAD MEP",
        Electrical => "AutoCAD Electrical",
        Plant3D => "AutoCAD Plant 3D",
        _ => "an AutoCAD-based product",
    };
}
