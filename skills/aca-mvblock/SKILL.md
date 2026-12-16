---
name: aca-mvblock
description: Build AutoCAD Architecture multi-view (MV) blocks from scratch through Nodal AcadMcp - a 1:1 3D model plus hidden-line 2D views, wired to the right display representations and view directions, with ACA's naming conventions. Use when asked to model furniture, fixtures, appliances, equipment or lighting as an MV block from a photo, sketch, catalog sheet or description, or to inspect, rename or repair an MV block definition.
---

# Multi-view blocks with Nodal AcadMcp

An MV block is a **definition** (`MultiViewBlockDefinition`, Style Manager > Multi-Purpose Objects) placed as **references** (`MultiViewBlockReference`, `AEC_MVBLOCK_REF`). The definition holds no geometry of its own. It maps ordinary blocks, the **view blocks**, to **display representations** and **view directions**. A reference shows the view block assigned to the active rep and to the direction it is seen from.

- **The display configuration picks the rep.** For example, Medium Detail with a Top view uses the Plan set, which turns on the General rep. An exact Front/Back/Left/Right view uses Section_Elev, which also turns on General. Any other view uses the Model set and the Model rep. Reflected uses Rcp.
- **Directions are judged in the reference's own frame.** Top, Bottom, Front, Back, Left and Right count only for exact axis views. Anything else, including isometrics, perspectives and elevations of a reference rotated in plan, is **Other**.
- **There is no fallback.** A rep with nothing on a direction draws nothing; the Model set never borrows from General. A definition built without a Model rep, or without Other, vanishes in 3D. A new definition has zero reps, and a new view definition has every direction off.

## The layout to build

This is the layout of ACA's own modern content: about 380 definitions in the 2027 Imperial and Metric libraries, Solid3d models.

| Rep (internal name) | View block → directions |
|---|---|
| General (`AecDbDispRepMvBlockRef`) | `_Top` → Top, `_Bottom` → Bottom, `_Front` → Front, `_Back` → Back, `_Left` → Left, `_Right` → Right, `_Model` → Other |
| Model (`AecDbDispRepMvBlockRefModel`) | `_Model` → all seven |
| Reflected (`AecDbDispRepMvBlockRefRcp`), ceiling items only | `_Bottom` → Top and Bottom (the underside, the way an RCP shows it), elevations as General, `_Model` → Other |

Leave the Plan, Plan High Detail and Plan Low Detail reps empty: the Plan sets also turn on General, and two reps that both carry blocks draw both. ACA's own content leaves them empty too.

`MvbBuild` produces exactly this layout.

**View-block geometry.** It is drawn in place, in the block's frame:

- `_Top` and `_Bottom`: flat at Z = 0.
- `_Front` and `_Back`: in the XZ plane at the front and back faces.
- `_Left` and `_Right`: in the YZ plane at the side faces.
- `_Model`: the solids.

**Properties.** Everything sits on layer 0:

- 2D views: ByBlock colour, linetype and lineweight, so they take the reference's properties. Each also gets one outline Region, which hides what is behind it in hidden and shaded styles.
- Model: ByLayer, with a render material per part, plus four DBPoints on Defpoints at the footprint corners as snap nodes.
- Block units = INSUNITS.

## Names and descriptions

- **Definition name:** `<Discipline>_<Category>_<Item>`, in title case. Put the distinguishing size or variant in the item, for example `Furn_Desk_Executive 72x36`, `Plumb_WC_Wall Hung - Elongated`, `Appl_Range_Rangetop 30-Inch`, `Case_Tall_Double Door 24x84`.
- **Description:** `<Discipline word>: <Category>: <Item>`, for example "Furniture: Desk: Executive 72x36". Descriptions show in Style Manager and in the Content Browser.
- **View blocks:** `<definition>_Top`, `_Bottom`, `_Front`, `_Back`, `_Left`, `_Right`, `_Model`. Older content uses `_P` (plan), `_F`, `_L`, `_R`, `_M` and sometimes `_B`/`_K` (back). Recognise those when reading, but don't create them.
- **Units prefix:** never add `I_` or `M_`. That prefix is legacy; the block's units record the units.
- Names must be unique across MV definitions and blocks. `MvbBuild` refuses to overwrite: rebuild with `MvbRemove` first.

| Prefix | Discipline word | Typical categories | Layer key (AEC Title Case NCS) |
|---|---|---|---|
| Furn | Furniture | Chair, Table, Desk, Sofa, Bed, Dresser, Wardrobe, System, Misc | FURN → I-Furn |
| Case | Casework | Base, Wall, Tall | CASE → A-Case |
| Appl | Appliance | Range, Refrigerator, Washer, Dryer, Dishwasher | APPL → A-Appl |
| Equip | Equipment | Office, Food Service, Misc | EQUIP → G-Eqpm |
| Plumb | Plumbing | WC, Lavatory, Sink, Shower, Tub, Accessory | PFIXT → P-Fixt (accessories TOILACC) |
| Elec | Electric | Pendant, Fluorescent, Incandescent, Wall Lamp | LIGHTCLG → E-Lite-Clng, LIGHTW → E-Lite-Wall |
| Site | Site | Bench, Bollard, Light, Sign, Vehicle | SITE → C-Site, VEHICLES, PLANTS |

Other layer standards map keys to other layers. `MvbLayerForKey` resolves the key through the drawing's own standard and creates the layer from the key's definition. When the key is missing, `MvbBuild` warns and leaves the reference on the current layer.

## The block frame (insertion point)

Build every part 1:1 in drawing units, in the block's own frame.

- **Orientation:** +Z is up and Z = 0 is the floor. The object's **front faces -Y**: ACA's Front view looks from -Y toward +Y.
- **Against-wall objects:** anything normally placed with its back to a wall. That includes sofas, beds, desks, dressers, wardrobes, cabinets, appliances, WCs, lavatories and nightstands. Origin at the **midpoint of the back edge**; the object lies in Y ≤ 0.
- **Free-standing objects** (tables, chairs, stools, ottomans, plants, bollards): origin at the **centre of the footprint**.
- **Corner units:** origin at the back-left corner, X ≥ 0, Y ≤ 0.
- **Mounted items** (wall cabinets, wall lamps, pendants, medicine cabinets): keep their mounting height inside the geometry, with the reference at floor level. ACA's content does the same; for example, its troffers sit at Z 96 to 101.5.
- Floor-standing parts must reach Z = 0 exactly. Run legs past the floor and cut them flat with `MvbCutBelow`.

## Workflow

This needs Nodal AcadMcp 0.3.3 or later: the builder hands its temporary objects to `run_csharp`'s `Own(...)`.

Run everything through `run-mvblock.ps1` in this skill's folder: use its full path. It sends one `run_csharp` call with [mvblock-builder.cs](mvblock-builder.cs) as the prelude and your file as the code. Each run is one transaction and one undo step, and the script prints what the code returns.

```bash
powershell -NoProfile -ExecutionPolicy Bypass -File <skill folder>/run-mvblock.ps1 -Code <file.cs> [-PreviewDir <folder>]
```

1. **Read the drawing.** Run a file containing `return MvbInfo();`. It reports:
   - the drawing and its INSUNITS;
   - the layer standard and where FURN maps;
   - every MV definition already present.

   Work in the drawing the user means, and make sure your name is free.
2. **Fix the dimensions before modelling.**
   - Order of preference: dimensions the user gave, then a printed catalog or spec sheet, then proportions measured in the image against one known dimension, then standard sizes.
   - Typical heights: seat 18″, bar seat 30″, counter seat 24″, table and desk 29 to 30″, counter 36″, bar 42″, nightstand 24″, wall cabinets mounted at 54″, with a 12 to 13″ deep box.
   - Write down every dimension that is derived or assumed, and report it.
   - From a photo: identify the object, pick the most reliable reference (overall height or seat height), measure proportions off the image, and say the results are measured.
3. **Decompose.**
   - List the parts and choose a primitive for each. Choose the insertion convention.
   - Model what reads at 1:1 in plan and elevation: legs, aprons, tops, drawer fronts, pulls, cushions, shades. Skip screws, joinery and hidden internals.
   - Keep parts separate; the projection unions them. Separate parts let each carry its own material. Parts touch; they do not run through each other. An overlap does not show in the 2D views, but the 3D model still carries it. Run `check_interference` on the parts, and report any overlap you keep on purpose, such as the sofa example's back cushions, which sink half an inch into the seat cushions.
4. **Write the code file.** Start from the closest [example](examples/):
   - `nightstand.cs`: boxes, tapered legs, eased edges, knobs.
   - `stool-and-pendant.cs`: lathe, tubes, torus, `MvbCutBelow`, a ceiling item with a plan symbol.
   - `sofa.cs`: profiled extrusions with bulges, cushions, leaning parts, named dimensions.

   Begin the file with `MvbRemove(name, eraseReferences: true)` so a rerun rebuilds cleanly, and end it with `MvbBuild(...)` at an empty spot, unrotated. Keep the file: it is the replayable record of the block.

   Every object your code makes that does not end up in the block must be disposed: a solid used only as a cutting tool, a `Clone()`, a profile, a Brep. The builder's helpers do this for what they make, and `MvbSubtract` and `MvbUnite` dispose their tools. For anything else, wrap it in `Own(...)` as you make it, as the pendant's plan symbol does. An undisposed object is deleted later on the garbage collector's thread, and that has crashed AutoCAD.
5. **Run it with `-PreviewDir`.**
   - The script exports four views of the new reference: `top`, `front` and `left` in 2D wireframe (the General rep's 2D blocks) and `se-iso` in Realistic (the Model rep with materials).
   - It takes the handle from the report's `reference <handle> at` line. The handle changes on every rebuild, because `MvbRemove` erases the old reference.
   - Only 2D wireframe isolates the reference; the Realistic image shows anything else in view. To export other views by hand, use `Nodal.AcadMcp.Server.exe call export_drawing_preview @args.json` with `handles`, `direction`, `visualStyle`, `path` and `inline: false`.
6. **Check the report and the images.**
   - The model extents must equal the intended overall size.
   - Act on every `WARNING`: a part off the floor, an origin outside the footprint, a missing layer key. Read the notes, such as edges that `MvbFilletAll` left sharp.
   - Opposite views should give matching outline areas.
   - In the images, hidden lines must be gone and the front must face the viewer. Compare against the source, fix the code, and rerun. A rotated reference would show its `_Model` in WCS elevations, so judge elevations on an unrotated one.
7. **Report and save.** Report the name, description, overall size, insertion convention, layer, and every assumption. Save the drawing when the user wants it kept. A drawing that has never been saved needs its real name first.

`MvbDescribe(name)` prints any definition's reps, its blocks with their directions, each block's extents, and anything off layer 0. Use it to study existing or stock blocks before copying their pattern. Read-only snippets such as `MvbInfo` and `MvbDescribe` run fine with the prelude; `-NoPrelude` sends plain `run_csharp` code.

## Builder reference (mvblock-builder.cs)

**Parts**
- `MvbAdd(solid, material)` queues a part for `MvbBuild`.
- `MvbMaterial(name, r, g, b, update)` makes a colour-only render material.
  - An existing material of that name is reused untouched; pass `update: true` to recolour one you created.
  - It sets ambient and specular explicitly. Left at their default (Inherit), they take the object's layer colour and tint every face with it.

**Primitives**
- All primitives are built in the block frame and returned non-resident. You may also `TransformBy` any part yourself.
- `MvbBox(x0,y0,z0,x1,y1,z1)` and `MvbRoundedBox(x0,y0,x1,y1,z0,z1,cornerRadius)`, with vertical corners rounded.
- `MvbCylinder(base, axis, radius, length, topRadius)`: a cylinder, or a frustum or cone when `topRadius` differs.
- `MvbSphere(centre, r)`, `MvbTorus(centre, axis, R, r)`.

**Profiles**
- `MvbExtrudePlan(pts, z0, z1, bulges)` extrudes a plan outline vertically.
- `MvbExtrudeFront(xz, y0, depth, bulges)` extrudes an elevation outline (X across, Z up) toward +Y.
- `MvbExtrudeSide(yz, x0, width, bulges)` extrudes a side outline (Y across, Z up) toward +X.
- `MvbExtrude(profile, depth, origin, xAxis, yAxis)` covers any other plane.
- `MvbRevolve(radiusHeight, axisBase, axis, bulges)` makes lathe-turned parts.
- **Bulge rules.** Bulge *i* belongs to the segment leaving point *i*. It equals tan(arc angle / 4), and it is positive for a counter-clockwise arc in the profile's own 2D axes (for Front: X right, Z up). Mirrored parts flip the sign.
- `MvbProfile(pts, bulges, closed)` makes a polyline.
- `MvbRoundCorners(pts, radius, closed)` returns points and bulges with filleted corners.

**Tubes**
- `MvbTube(path, radius, wall)` sweeps a round tube along a `Line` or a rounded path; `wall` makes it hollow.
- `MvbPlanePath(pts, bulges, origin, xAxis, yAxis)` places such a path in any plane.
- Round the corners first: a sharp corner may fail to sweep.

**Placing parts**
- `MvbMove(solid, dx, dy, dz)` and `MvbRotate(solid, degrees, basePoint, axis)` transform in place.
- `MvbMirrorX(solid)` returns a mirrored copy across X = 0.

**Edits**
- `MvbUnite(a, ...)`, `MvbSubtract(a, ...)`.
- `MvbCutBelow(solid, z)` trims a part at the floor.
- `MvbFilletAll(solid, r)` **returns** the rounded solid; always use the return value.
  - It rounds every crease.
  - Smooth (tangent) seams cannot be rounded, so it skips them and adds a note to the report. These come from `MvbRoundCorners`/`MvbRoundedBox` outlines, or wherever a line runs tangentially into an arc.
  - Keep r below half the thinnest dimension.

**Build**
- `MvbBuild(name, description, layerKey, layer, insertAt, rotationDegrees, ceilingMounted, topSymbol, outlines, snapPoints)`.
- `topSymbol` replaces the projected `_Top` with your own plan symbol, drawn in the block frame at Z = 0. Use it only when the drafting standard calls for a symbol rather than the outline.
- `insertAt` places one reference.

**Maintenance**
- `MvbInfo()`, `MvbDescribe(name)`, `MvbRemove(name, eraseReferences)`, `MvbLayerForKey(key, create)`, `MvbEnsureLayer(name, ...)`.

**Plan-only symbols**
- These are blocks with no 3D model: tags, 2D plants, people. Compose them from `MvbNewBlock`, `MvbAppend` and `MvbRepDef`, as ACA does.
- General: the plan block on Top and Bottom. Model: the same block on all seven directions, so it does not vanish in 3D. Add Reflected for ceiling symbols.
- Annotative tags need annotative view blocks.

## How it works, and what was measured

- **Hidden lines.**
  - AutoCAD's own `Section.GenerateSectionGeometry` removes them. A `Section2d` plane is placed outside the object for each direction, with background geometry on and hidden lines off.
  - It runs in a side database on the **union** of the parts, so one part hides another.
  - Its curves come back on the section plane. They are copied through `GetGeCurve`/`CreateFromGeCurve`, which leaves them free of any database, and then moved onto the face plane.
  - Tangent-edge lines are off, so a smooth junction, such as a rolled arm meeting its panel, draws no line in the 2D views.
- **Outline regions.**
  - The projected curves are split at their mutual intersections before `Region.CreateFromCurves`; the curves meet at T-junctions, so without the split the loops are lost.
  - It is best effort. Views made of tubes and tori may get no outline, which only affects hidden and shaded display.
- **Fillets.**
  - The script host does not reference the Brep assembly, so it is reached through reflection.
  - Creases are found by sampling a small circle around each edge's midpoint. A smooth edge has about half the circle inside the solid; a crease has clearly more or less. The Brep is built from a `FullSubentityPath` in a side database, because only then do edges report their subentity paths.
- **Materials.** A colour-only material needs a diffuse map with blend factor 0 and overridden ambient and specular colours. Otherwise it renders in the object's colour.
- **API gotchas.**
  - Cloning a database-resident entity into another database throws `eWrongDatabase`; build parts non-resident.
  - An erased definition or block keeps its name until the transaction commits; `MvbRemove` renames before erasing.
  - `UpdateViewInstances` throws `eNotApplicable` on a reference created in the same transaction; `RecordGraphicsModified(true)` is enough.
  - Brep `GetPointContainment` returns the containing entity and gives its answer through the `out` argument.

## Packaging for the Content Browser (optional)

ACA's library ships one MV block per DWG. The reference sits at the origin on layer 0, and a `DesignCenterContent` record in `AEC_DC_CONTENT` carries the layer key, description, icon, unit scaling and anchor. Package a finished block interactively with `AECCREATECONTENT`, content type Multi-View Block. Building those files programmatically has not been verified here.
