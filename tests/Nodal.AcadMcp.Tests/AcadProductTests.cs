using Nodal.AcadMcp.Contracts;
using Xunit;

namespace Nodal.AcadMcp.Tests;

/// <summary>
/// Telling the AutoCAD-based products apart. The same acad.exe runs all of them and reports
/// itself as "AutoCAD", so the product id in the session's registry key is what separates a
/// Civil 3D session from an AutoCAD Architecture one.
/// </summary>
public class AcadProductTests
{
    [Theory]
    [InlineData(@"SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A100:409", AcadProduct.Civil3D)]
    [InlineData(@"SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A101:409", AcadProduct.AutoCAD)]
    [InlineData(@"SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A102:409", AcadProduct.Map3D)]
    [InlineData(@"SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A104:409", AcadProduct.Architecture)]
    [InlineData(@"SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A117:409", AcadProduct.Plant3D)]
    [InlineData(@"Software\Autodesk\AutoCAD\R26.0\acad-a104:40C\", AcadProduct.Architecture)]
    [InlineData(@"SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A104", AcadProduct.Architecture)]
    [InlineData(@"SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A199:409", AcadProduct.Other)]
    [InlineData(@"SOFTWARE\Autodesk\AutoCAD\R26.0", AcadProduct.Other)]
    [InlineData("", AcadProduct.Other)]
    [InlineData(null, AcadProduct.Other)]
    public void The_product_id_in_the_registry_key_names_the_product(string? key, string expected)
    {
        Assert.Equal(expected, AcadProduct.Kind(key));
    }

    [Fact]
    public void The_product_id_is_the_last_part_of_the_key_without_its_language()
    {
        Assert.Equal("ACAD-A100", AcadProduct.ProductId(@"SOFTWARE\Autodesk\AutoCAD\R26.0\ACAD-A100:409"));
        Assert.Null(AcadProduct.ProductId(@"SOFTWARE\Autodesk\AutoCAD\R26.0"));
    }

    [Fact]
    public void Every_kind_has_a_name_to_show()
    {
        Assert.Equal("Civil 3D", AcadProduct.DisplayName(AcadProduct.Civil3D));
        Assert.Equal("AutoCAD Architecture", AcadProduct.DisplayName(AcadProduct.Architecture));
        Assert.Equal("an AutoCAD-based product", AcadProduct.DisplayName(AcadProduct.Other));
    }
}
