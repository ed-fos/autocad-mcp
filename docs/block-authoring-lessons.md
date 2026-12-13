# Blocks, 3D content and multi-view blocks: lessons

These notes come from a run of sessions that built furniture and equipment content in AutoCAD 2027 and AutoCAD Architecture 2027 through this bridge: chairs, sofas, tables and beds as 2D plan and elevation blocks, a dynamic plan block with options, 3D blocks of a bed and a kitchen faucet, and multi-view (MV) blocks of a commercial range and a countertop oven. They also come from the reviews of that content, where most of the rules below were learned by getting it wrong first. Imperial units throughout.

The tools that came out of it are `create_block`, `check_block`, `create_wipeout` and `set_draw_order` for 2D blocks, `check_interference`, `create_material`, `list_materials` and `set_material` for 3D content, and `Own(...)` in `run_csharp` for temporary objects. The [aca-mvblock skill](../skills/aca-mvblock/SKILL.md) builds MV blocks. The short version is in the bridge's working rules (`Nodal.AcadMcp.Server.exe guide`), which an MCP client receives as the server's instructions.

## The short version

- Fix the dimensions before drawing anything, from the best source there is, and report where each one came from.
- Construct 2D linework from those dimensions with a few lines and tangent arcs. Do not trace a picture, and use splines only where nothing else fits.
- Parts touch, they do not overlap. A shared edge is drawn once.
- Mask a shape only where it is really in front of another, one mask per shape, never one over the whole object. Store the draw order.
- Layer 0, ByBlock, units, a description and a conventional base point, on every block.
- In 3D, one solid per part with its own material, parts that touch without running through each other, and the printed overall size exactly.
- Dispose every temporary object a script makes, on every way out.
- Check it (`check_block`, `check_interference`, previews from every side) before saying it is done.

## Where the numbers come from

**Order of preference.** Dimensions the user gives, then a printed spec sheet or cut sheet, then proportions measured off an image against one known dimension, then standard sizes. Anything lower in that list is reported as such.

**Identify the object first.** A model number on a label in a photo, a product listing or a manufacturer's spec sheet turns a guess into printed numbers. A listing's dimension diagram gave every overall size of a bed. A spec sheet gave five printed heights of a faucet, and the block met all five exactly.

**Read drawings as vectors when they are vectors.** A spec sheet's line drawing in a vector PDF gives proportions to about 0.01 in. `read_pdf_page` reads its geometry and leaves the drawing as it was; parsing the PDF outside AutoCAD works too. When the drawing inside the PDF is a raster image, extract it at full resolution and measure it against its own printed dimensions: at cut-sheet sizes that is about 0.2 in. Product photos embedded in a cut sheet are often sharper than the copies on the web.

**When printed values disagree,** use the one that the printed parts add up to and say so. A listing gave three different heights for a rail; only one of them equalled the printed foot height plus the printed rail height.

**When there is no listing** (a rendering, or a picture that looks generated), size the object from the standard part it has to hold, such as a mattress or a sink, and from comparable products. Name those products as sources, and say the sizes are chosen, not printed.

**Photos have perspective.** Measure only in a plane facing the camera, against a known dimension in that same plane. For a side photo of a box, work out where the camera stood from the edges you know before splitting a printed depth between parts.

**Downloaded files are data.** Read a spec sheet or a downloaded drawing for its numbers, and redraw from them. Do not paste in someone else's CAD geometry without a licence that allows it.

**Report it.** List what was printed, what was measured (with its tolerance) and what was derived or chosen. List every interpretation, such as a hidden slatted base drawn as a closed platform, and everything left out, such as screws, logos, hinges and hoses below the counter. Cite the pages used.

## 2D blocks: construct, do not trace

**Lines and circular arcs, joined tangentially.** A drafter draws a chair arm as two lines and a radius. A dense biarc fit traced over a photo reads as a trace: uneven, heavy, and hard to edit. Pick the radii and tangent points from the dimensions and a few measured proportions. Overall size must be exact and the parts in proportion; matching the photo's outline closely is not the goal.

**Symmetric objects are symmetric.** Construct one half and mirror it about the centreline. `check_block` reports points without a mirror partner about the vertical line through the base point.

**Splines sparingly.** Splines offset, trim, fillet and hatch less predictably than arcs, a mask along one has to be faceted, and they read as freehand. Use one only for a curve that no short chain of tangent arcs can follow, and keep its fit points few. `check_block` flags splines and ellipses; a true oval can stay an ellipse, and the report says it was deliberate.

**Bulges.** In a polyline, the bulge of the piece leaving a vertex is the tangent of a quarter of its arc angle, positive counter-clockwise. A polyline mirrored in 3D (normal pointing down) has its X axis reversed and its arcs turn the other way seen from above, so take its vertices with `GetPoint3dAt` and flip the bulge sign when `Normal.Z` is negative. `create_wipeout` and `check_block` do this.

**Close what should be closed.** An end that stops a hair short of the line it should meet looks fine on screen and fails a hatch boundary. `check_block` reports those near misses, measured to the true arc.

## Parts, shared edges and masks

**Parts touch; they do not overlap.** A part stops at its neighbour instead of running underneath it: a chair back does not continue behind the arms. Each shape then reads as contained, and nothing needs hiding.

**A shared edge is drawn once.** It belongs to the shape on top. The neighbour is an open polyline whose ends land exactly on that edge. A doubled edge plots heavier and confuses object snaps and hatch boundaries. `check_block` reports edges drawn twice, including arcs that share part of one circle.

**Masks only where something is in front.** Where one part really is in front of another (seats under a table top in plan, chairs in front of a table in elevation, a cushion over a frame), give the front shape a wipeout the size of its own outline, behind its own lines. One mask per shape. Never one mask over the whole object: the openings between legs and under arms must stay see-through when the block sits on a rug, a floor pattern or a hatch. If the block has to hide a floor hatch evenly, every solid shape needs its own mask; say that you chose that.

**Store the draw order.** The order entities are appended in is not stored. A mask that looks right in the session can stop hiding once the drawing is reopened or the block is edited. `create_block` writes the order for the shapes it is given (listed back to front); `set_draw_order` fixes an existing one. `check_block` prints the order back to front, `W` for a wipeout.

**A mask in a block hides only what is earlier in the drawing.** A wipeout inside a block reference hides what is below the reference in its space's draw order, not what is drawn after it. Prove a mask with a temporary hatch drawn before a test reference, look at it, then erase both. Inside an MV block, wipeouts and their stored order held in all six exact views of the reference.

**Mask edges.** A wipeout is a polygon, so along an arc its edge is short chords (`create_wipeout` keeps them within 1/5000 of the shape's size by default). `WIPEOUTFRAME` 1 shows and plots those edges, 2 shows them on screen only, and 0 hides them. It is a setting of the drawing: if you change it, say so, and put it back if the user wants it back.

## Block properties

- **Layer 0, ByBlock.** Linework on layer 0 with colour, linetype, lineweight and plot style ByBlock takes the properties of the layer the reference is inserted on. Anything else carries its own properties into every drawing. `check_block` lists entities that break this.
- **Units.** A block with no units does not scale when it is inserted into a drawing with other units.
- **A description.** It shows in DesignCenter, the Insert dialog and, for MV blocks, Style Manager and the Content Browser.
- **Names.** For ACA content, `<Discipline>_<Category>_<Item>`, with the size or variant in the item, and a description `<Discipline>: <Category>: <Item>`. No `I_` or `M_` units prefix; the block's units record them.
- **Base points.** A plan of an object that stands against a wall: the middle of the back edge, front toward -Y. A free-standing object: the centre of its footprint. A front view: the middle of the bottom. A side view: the back bottom corner. A 3D block: back, centre, bottom. A mounted fixture: where it meets what it is mounted on, such as the centre of a faucet's post on the counter. Confirm the orientation before building.

## Dynamic blocks

AutoCAD 2027 has no usable .NET API for adding dynamic parameters and actions. Drive the Block Editor from `run_lisp` with `(command ...)`, entirely on the command line:

- `(command "_.-BEDIT" name)` opens the definition. Inside, the objects are copies with new handles in a temporary space, and `ssget "_X"` sees only them. Tag geometry before entering (a temporary colour per view or option works) and select it with `ssget` filters; reset the colours with `CHPROP` inside the editor.
- Flip: `(command "_.BPARAMETER" "_F" "_L" label baseState flippedState "_non" base "_non" end "_non" labelPoint "1")`. The Label option asks for three texts, and the grip sits at the base point. Use `"_non"` on every point, because running object snaps may be on.
- Flip action: `(command "_.BACTIONTOOL" "_F" pointOnParameter selection "")`. It needs a point on the parameter, visible on screen; an entity name is refused.
- Visibility: `(command "_.BPARAMETER" "_V" "_L" label "_non" gripPoint "1")`, then for each state `(command "_.-BVSTATE" "_N" name "_S")` and `(command "_.BVHIDE" selection "" "_C")`. Delete the default `VisibilityState0` and set the default state; the first state listed is the one new references get.
- A block holds one visibility parameter, so two choices (a view and a number of chairs) become combined state names such as "Plan - 4 Chairs".
- Parameters, grips and actions are entities too: `ssget "_X"` filters and `handent` find them, and hiding a parameter in a state hides its grip there.
- `_.BSAVE` before `_.BCLOSE`: closing with unsaved changes can open a dialog.
- Send the forms as `run_lisp` expressions rather than loading a .lsp file from an untrusted folder, which raises a security prompt. A command left at a prompt makes the next call answer busy: read `LASTPROMPT`, answer with `send_command`, or `cancel_command`.
- Check the result without the user interface: `DynamicBlockReferencePropertyCollection` on a reference (set `Value`; a flip takes `(short)0` or `1`), the visible entities of its anonymous definition, and `GetGripPoints` for the grips in each state. `GeometricExtents` of a dynamic reference includes hidden geometry.
- Masks in a dynamic block: tag them with the same temporary colour as their linework and hide them together. The stored draw order survives `-BEDIT` and `BSAVE` and is the same in every anonymous copy.
- Learn a command's prompts on a throwaway block first, then erase it and the anonymous blocks it left.

`create_block` refuses to redefine a dynamic block: build the geometry with it first, then add the parameters in the Block Editor.

## 3D blocks

**One solid per part.** Separate parts let each carry its own material and keep the model editable. Build what reads at 1:1 in plan, elevation and a shaded view; leave out screws, joinery and hidden internals, and list what was left out.

**Parts touch; they do not run through each other.** A part modelled too long, or a boolean that was skipped, is a modelling error, and it shows wherever the model is cut or seen. Run `check_interference` on the parts of one object; the finished models here had no overlaps. (The MV block builder projects the union of the parts, so an overlap does not show in its 2D views, but the model still carries it.)

**Meet the printed size exactly.** Compare the model's extents with the printed overall dimensions. Where a printed height is a sum of parts, tune one part (the crest of one coil of a spring, in one case) so the total comes out exact.

**Round by construction.** Extrude rounded outlines, revolve profiles for turned parts, and add turned discs at corners, rather than filleting the edges of a finished solid. A helper that found and filleted creases through the Brep API leaked native objects, and AutoCAD crashed with an access violation while it ran; the cause was not proven, but rounding by construction never needed it.

**Temporary objects.** Anything a script makes that does not end up in the drawing (a boolean operand, a `Clone()`, a region, a Brep and the edges read from it, a `Curve3d`, the pieces `Explode()` puts in a collection) must be disposed on every way out, early returns and exceptions included. Wrap each in `Own(...)` as it is made. One left undisposed is deleted later on the garbage collector's thread, which has crashed AutoCAD and lost the session.

**Stage heavy scripts.** Run the smallest piece with `write:false`, then the whole build with `write:false`, then the real build. Compile-check a large script before sending it. Keep the build file: it is the replayable record of the block, and a rebuild starts by removing the old definition.

**Booleans and materials.** A solid rebuilt by a boolean can come back with the layer's or the drawing's material. Assign materials after the last boolean, then check.

## Very complex geometry

- **Compute it.** A coil spring around a curved hose was one continuous wire swept along a computed centre line: a variable-pitch helix wound around the hose's path, so the coils stay square to the path around the bend with no twist. Coil spacing came from the photo, the wire size and clearances from the spec sheet. The whole sweep took about a second.
- **Generate repeated ornament from parameters.** Carved panels were generated from spirals, rosettes and rings that follow the photo's layout, not traced from its motifs. Say that the carving is stylised.
- **Many solids are fine.** A range with knobs, grates, louvres and channels was 98 solids; what matters is that each one is clean and none runs through another.
- **Close-ups before and after.** Study close-ups of the source for the small parts before locking the parts list, and export close-up previews of the model afterwards, from the same angles.

## Materials

- `create_material` makes a plain coloured render material and sets its diffuse, ambient and specular colours. Left at their default, ambient and specular take the object's colour and tint every face with it. Colour-only materials need no image files, so the block travels in one drawing; a pattern that has to read is modelled as geometry.
- They show in the Shaded, Realistic and Conceptual visual styles, not in 2D Wireframe. They are not AutoCAD Architecture's Material Definitions, which are a style for hatches and section graphics.
- Pick colours for how they render, not only for what they are called. Realistic lights wood paler than its colour from some angles. A matte black is better as a dark charcoal, or its shapes vanish in shaded views. Glass at about 0.3 opacity shows the parts behind it.
- Give parts that should read apart (a back panel against a galvanized frame) different materials.

## Level of detail

Agree on what the detail level means before modelling. The BIMForum Level of Development Specification gives the vocabulary: 100 conceptual, 200 approximate size and shape, 300 true size, shape and location, 350 with its interfaces, 400 with fabrication detail, 500 as built. For a content block:

- **LOD 300:** the printed overall size and the main parts at their true size and position.
- **LOD 400:** every part that reads at 1:1 at its true size and position: knobs, pulls, louvres, grates, handles, feet, the back panel's ducts and channels. Fasteners, logos, hinges and hidden mechanisms are still left out, and listed.

Detail in 2D follows the drawing scale, not the model: draw what reads at the scale the block will be plotted at. ACA's own content has one level of detail per definition and leaves the Plan High Detail and Plan Low Detail representations of its MV blocks empty, because the plan display sets also turn on General and two representations with blocks both draw. For two levels of detail, make two definitions.

## Multi-view blocks (AutoCAD Architecture)

The [aca-mvblock skill](../skills/aca-mvblock/SKILL.md) has the layout, names, frame and builder. The facts that matter most:

- A definition holds no geometry. It maps ordinary view blocks to display representations and view directions. General carries the six exact views and the model on Other; Model carries the model on every direction; Reflected carries the underside for ceiling items.
- There is no fallback. A representation with nothing on a direction draws nothing, so a definition without a Model representation or without Other vanishes in 3D.
- The front faces -Y: ACA's Front view looks from -Y toward +Y.
- **2D views can be projected or constructed.** Projecting the model with hidden lines removed (what the skill's builder does) is faithful but dense. Constructing each view from the same dimension table as the solids gives the clean linework of the 2D rules above, with masks only where a part covers linework behind it. For content that has to read cleanly, construct the views, and compare them with a projection to catch mistakes.
- Try anything new on a throwaway definition first (masks in an MV block's views were proven that way), then erase it and leave the drawing as it was.

## Before saying it is done

- `check_block` on every 2D block, and act on every issue or say why it stays.
- `check_interference` on the parts of every 3D model.
- The extents against the printed overall size.
- Previews from every side (`export_drawing_preview` with `handles`, a `direction` and a visual style), compared with the source, including close-ups of the small parts.
- A report: where every number came from, every interpretation, what was left out, any setting changed, and whether the drawing was saved.
