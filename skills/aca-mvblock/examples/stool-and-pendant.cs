var log = new List<string>();
foreach (var n in new[] { "Furn_Chair_Bar Stool - Round Seat 30H", "Elec_Pendant_Cone Shade 14 Dia" })
    log.Add(MvbRemove(n, eraseReferences: true));

// Bar stool, free-standing: origin at the footprint centre, seat top at 30".
var steel = MvbMaterial("Sample Black Steel", 35, 35, 38);
var oak = MvbMaterial("Sample Oak", 192, 152, 102);
MvbAdd(MvbRevolve(new[] { new Point2d(0, 29), new Point2d(7, 29), new Point2d(7.5, 29.5), new Point2d(7.5, 30.5), new Point2d(7, 31), new Point2d(0, 31) },
    Point3d.Origin, Vector3d.ZAxis, new[] { 0.0, 0.414, 0, 0.414, 0, 0 }), oak);                           // seat, rounded rim
MvbAdd(MvbCylinder(new Point3d(0, 0, 26.5), Vector3d.ZAxis, 3.0, 2.5), steel);                              // seat plate
foreach (var a in new[] { 45.0, 135, 225, 315 })
{
    var r = a * Math.PI / 180; var c = Math.Cos(r); var s = Math.Sin(r);
    var foot = new Point3d(9.0 * c, 9.0 * s, 0) + (new Point3d(9.0 * c, 9.0 * s, 0) - new Point3d(2.6 * c, 2.6 * s, 27)).GetNormal() * 1.0;
    MvbAdd(MvbCutBelow(MvbTube(new Line(foot, new Point3d(2.6 * c, 2.6 * s, 27)), 0.5)), steel);   // splayed legs, run past the floor and cut flat
}
MvbAdd(MvbTorus(new Point3d(0, 0, 10), Vector3d.ZAxis, 6.6, 0.35), steel);                                   // footring
log.Add(MvbBuild("Furn_Chair_Bar Stool - Round Seat 30H", "Furniture: Chair: Bar Stool - Round Seat 30H",
    layerKey: "FURN", insertAt: new Point3d(400, 110, 0)));

// Ceiling pendant: mounted height kept inside the block, reference at floor level.
var shade = MvbMaterial("Sample White Enamel", 235, 235, 230);
MvbAdd(MvbCylinder(new Point3d(0, 0, 107.5), Vector3d.ZAxis, 2.5, 0.5), shade);                              // canopy at a 108" ceiling
MvbAdd(MvbCylinder(new Point3d(0, 0, 86), Vector3d.ZAxis, 0.12, 21.5), steel);                               // cord
MvbAdd(MvbSubtract(MvbCylinder(new Point3d(0, 0, 80), Vector3d.ZAxis, 7, 6, 1.2),
                   MvbCylinder(new Point3d(0, 0, 79.9), Vector3d.ZAxis, 6.85, 6.0, 1.05)), shade);            // cone shade shell
MvbAdd(MvbSphere(new Point3d(0, 0, 82), 1.5), shade);                                                       // lamp
// Own(...): if MvbBuild throws before appending them, they are disposed when the call ends.
var symbol = new List<Entity> { Own(new Circle(Point3d.Origin, Vector3d.ZAxis, 7)),
    Own(new Line(new Point3d(-4.95, -4.95, 0), new Point3d(4.95, 4.95, 0))), Own(new Line(new Point3d(-4.95, 4.95, 0), new Point3d(4.95, -4.95, 0))) };
log.Add(MvbBuild("Elec_Pendant_Cone Shade 14 Dia", "Electric: Pendant: Cone Shade 14 Dia",
    layerKey: "LIGHTCLG", insertAt: new Point3d(430, 110, 0), ceilingMounted: true, topSymbol: symbol));
log.Add("---\n" + MvbDescribe("Elec_Pendant_Cone Shade 14 Dia"));
return string.Join("\n", log);
