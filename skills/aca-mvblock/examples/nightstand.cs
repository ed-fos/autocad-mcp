// Sample: two-drawer nightstand, 20 W x 16 D x 24 H, against a wall (origin = back-edge midpoint).
var removed = MvbRemove("Furn_Table_Nightstand - 2 Drawer 20x16", eraseReferences: true);
var wood = MvbMaterial("Sample Walnut", 96, 62, 40);
var metal = MvbMaterial("Sample Brass", 181, 151, 72);
foreach (var x in new[] { -8.5, 8.5 }) foreach (var y in new[] { -14.5, -1.5 })
    MvbAdd(MvbCylinder(new Point3d(x, y, 0), Vector3d.ZAxis, 0.5, 6, 0.75), wood);    // tapered legs
MvbAdd(MvbBox(-10, -16, 6, 10, 0, 23), wood);                                          // case
MvbAdd(MvbFilletAll(MvbBox(-10.5, -16.5, 23, 10.5, 0, 24), 0.25), wood);                // top, eased edges
foreach (var (z0, z1) in new[] { (7.0, 14.25), (15.0, 22.25) })
{
    MvbAdd(MvbFilletAll(MvbBox(-9.25, -16.375, z0, 9.25, -16, z1), 0.06), wood);        // proud drawer front
    var zc = (z0 + z1) / 2;
    MvbAdd(MvbCylinder(new Point3d(0, -16.375, zc), -Vector3d.YAxis, 0.18, 0.6), metal); // knob stem
    MvbAdd(MvbSphere(new Point3d(0, -17.2, zc), 0.45), metal);                            // knob
}
var built = MvbBuild("Furn_Table_Nightstand - 2 Drawer 20x16", "Furniture: Table: Nightstand - 2 Drawer 20x16",
    layerKey: "FURN", insertAt: new Point3d(360, 120, 0));
return removed + "\n" + built + "\n---\n" + MvbDescribe("Furn_Table_Nightstand - 2 Drawer 20x16");
