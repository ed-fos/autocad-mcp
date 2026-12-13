// Three-seat sofa, rolled arms, 84 W x 36 D x 32 H, against a wall (origin = back-edge midpoint,
// front faces -Y). Plinth base on four tapered legs, seat deck, two seat cushions, three leaning
// back cushions against a sloped back frame.
var name = "Furn_Sofa_Three Seat - Rolled Arm 84x36";
var log = new List<string> { MvbRemove(name, eraseReferences: true) };
var fabric = MvbMaterial("Upholstery Mid Grey", 128, 128, 128);
var wood = MvbMaterial("Wood Dark Stained", 62, 42, 30);

// ---- dimensions (given: W, D, H, arm width/top, leg height, seat height; the rest assumed)
double W = 84, D = 36, H = 32;
double legH = 4;            // given, about 4"
double plinthTop = 10;      // assumed: 6" upholstered plinth on the legs
double deckTop = 12.5;      // assumed: 2.5" seat deck
double seatTop = 18;        // given seat height (cushion top)
double armTop = 25, armW = 6;   // given
double xo = W / 2;              // 42: outside of the arm roll
double xi = xo - armW;          // 36: inside face of the arm
double rollR = armW / 2;        // 3: roll radius (full 6" round on top)
double armPanel = xo - 0.75;    // 41.25: arm outer panel set in 0.75 under the roll (assumed)
double armInner = xi + 0.25;    // 36.25: arm inner panel set in 0.25 under the roll, so the roll/panel edge is a crease that can be rounded
double plinthFront = -35.5;     // plinth and seat set back 0.5 from the arm fronts (assumed)

// ---- legs: tapered rounds, 0.6 r at the floor to 1.0 r under the plinth (assumed)
foreach (var sx in new[] { -1.0, 1.0 }) foreach (var y in new[] { -33.0, -2.5 })
    MvbAdd(MvbCylinder(new Point3d(sx * 38.75, y, 0), Vector3d.ZAxis, 0.6, legH, 1.0), wood);

// ---- plinth base frame
MvbAdd(MvbFilletAll(MvbBox(-armPanel, plinthFront, legH, armPanel, 0, plinthTop), 0.5), fabric);

// ---- rolled arms: front profile (X across, Z up) extruded front to back over the full depth
double cz = armTop - rollR;                                         // roll centre height, 22
double rc = xo - rollR;                                             // roll centre |x|, 39
double dzo = Math.Sqrt(rollR * rollR - Math.Pow(armPanel - rc, 2)); // outer panel meets the roll this far below its centre
double dzi = Math.Sqrt(rollR * rollR - Math.Pow(rc - armInner, 2)); // inner panel likewise
double sweep = Math.PI + Math.Asin(dzo / rollR) + Math.Asin(dzi / rollR);   // inner junction, over the top, to the outer junction
Solid3d Arm(double s)
{
    var pts = new[] { new Point2d(-s * armPanel, plinthTop), new Point2d(-s * armInner, plinthTop),
                      new Point2d(-s * armInner, cz - dzi), new Point2d(-s * armPanel, cz - dzo) };
    var bul = new[] { 0.0, 0.0, s * Math.Tan(sweep / 4), 0.0 };
    return MvbExtrudeFront(pts, -D, D, bul);
}
foreach (var s in new[] { 1.0, -1.0 })
    MvbAdd(MvbFilletAll(Arm(s), 0.75), fabric);

// ---- back frame: side profile (Y across, Z up) with a sloped front face and a rounded top
double frameBotY = -9, frameTopY = -5.5, frameTopZ = 28.5;          // assumed
MvbAdd(MvbExtrudeSide(new[] { new Point2d(frameBotY, plinthTop), new Point2d(0, plinthTop), new Point2d(0, frameTopZ), new Point2d(frameTopY, frameTopZ) },
    -armInner, 2 * armInner, new[] { 0.0, 0.0, 1.0, 0.0 }), fabric);
double lean = Math.Atan2(frameTopY - frameBotY, frameTopZ - plinthTop);   // ~10.7 deg

// ---- seat deck and two seat cushions
MvbAdd(MvbFilletAll(MvbBox(-armInner, -35.25, plinthTop, armInner, -8, deckTop), 0.4), fabric);
foreach (var (x0, x1) in new[] { (-36.0, -0.125), (0.125, 36.0) })
    MvbAdd(MvbFilletAll(MvbBox(x0, plinthFront, deckTop, x1, -8.75, seatTop), 1.5), fabric);

// ---- three back cushions, 6" thick, leaning on the frame face, tops at H
double cr = 2, ct = 6, cb = seatTop - 0.5;                          // sink 0.5 into the seat cushion
double yp = frameBotY + Math.Tan(lean) * (cb - plinthTop) + 0.1;    // back face on the frame face (0.1 overlap)
double L = (H - cb - cr - (ct - cr) * Math.Sin(lean)) / Math.Cos(lean) + cr;
foreach (var cx in new[] { -24.0, 0.0, 24.0 })
{
    var c = MvbFilletAll(MvbBox(cx - 11.875, yp - ct, cb, cx + 11.875, yp, cb + L), cr);
    MvbAdd(MvbRotate(c, -lean * 180 / Math.PI, new Point3d(0, yp, cb), Vector3d.XAxis), fabric);
}

log.Add(MvbBuild(name, "Furniture: Sofa: Three Seat - Rolled Arm 84x36", layerKey: "FURN", insertAt: new Point3d(480, 110, 0)));
log.Add("---\n" + MvbDescribe(name));
return string.Join("\n", log);
