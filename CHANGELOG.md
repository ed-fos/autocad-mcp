# Changelog

All notable changes to this project are documented here.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

AutoCAD compatibility is not encoded in the version number - it is in the release tag and the
asset name (e.g. `v0.1.0` / `Nodal.AcadMcp-acad2027-*.zip`), because supporting a new AutoCAD
year is a retarget rather than a feature bump.

## [Unreleased]

## [0.3.3] - 2026-12-15

Block authoring, Civil 3D and Vehicle Tracking, and an end to sessions left waiting behind a
dialog. 185 tools (91 AutoCAD, 80 AutoCAD Architecture, 14 Civil 3D), up from 159.

### Added
- Tools that define and check 2D blocks the way a drafter would:
  - `create_block` builds a block from shapes listed back to front, each with an optional
    wipeout the size of its own outline, or from entities already in the drawing. Everything goes
    on layer 0 with ByBlock properties, with units, a description and a stored draw order, in one
    undo step. It refuses anything that would put a block inside itself (a reference to it, or a
    leader or dimension that draws it), and an original on a locked layer unless `keepOriginals`
    is set.
  - `check_block` reports what a reviewer would: properties off layer 0 and ByBlock, missing
    units or description, splines and ellipses, linework that crosses linework with no mask above
    it, ends that stop just short (measured to the true arc), edges drawn twice (arcs that share
    part of a circle included), and a mask drawn above the linework or over the whole block. It
    also reports the size, counts, draw order and symmetry, and changes nothing, not even for a
    block that never stored a draw order.
  - `create_wipeout` (from points, or from a closed polyline or circle, mirrored ones included;
    a tilted one is refused) and `set_draw_order` do those two steps on their own.
- `check_interference` finds 3D solids that run through each other and measures their common
  volume on copies it discards. Up to 80 solids a call; solids in different spaces or blocks are
  not compared, and an overlap that cannot be measured is still reported.
- Render materials: `create_material` (a plain colour with its diffuse, ambient and specular
  channels all set, so it shades in the colour asked for, plus opacity and gloss),
  `list_materials` and `set_material`.
- `Own(...)` in `run_csharp`. A temporary object the snippet wraps in it (a boolean operand, a
  clone, a region, a Brep) is disposed when the call ends, on AutoCAD's main thread and whichever
  way the snippet left, unless it went into the drawing. One left undisposed is deleted on the
  garbage collector's thread, which has crashed AutoCAD. The result counts them as `released`.
- **Civil 3D.** The bundle loads in Civil 3D, the **Nodal MCP** panel appears on its Add-ins
  tab, and 14 tools cover a first set: `civil_status`, `list_civil_styles`, `list_surfaces`,
  `create_tin_surface`, `add_surface_points`, `get_surface_elevations`, `list_alignments`,
  `create_alignment`, `convert_alignment_stations`, `list_profiles`, `create_surface_profile`,
  `get_profile_elevations`, `list_cogo_points` and `create_cogo_points`. Objects are found by
  name or handle. The create tools take a style by name, or else use the one the drawing's
  settings name for new objects, and say which they used. The list tools page with `limit` and
  `offset`. Outside Civil 3D they answer `civil_unavailable`.
- **Autodesk Vehicle Tracking.** `vehicle_tracking_status` and `list_vehicle_tracking_objects`
  report whether it is installed and loaded, the commands it registers, and the swept paths,
  parking rows and junctions it has drawn (proxies included), in model space or the current
  space. Vehicle Tracking has no programming interface, so they only read.
- `refresh_section` (AutoCAD Architecture) updates 2D sections and elevations through the API,
  with no dialog. Each result keeps its handle, position, layer, style and hand edits to its
  linework. It takes results, section or elevation lines (whose results it finds beside them and
  on every layout), or every result in a space, and reports which ones changed. Plain lines,
  text and other entities inside a line's box that are not part of the model stay out of the
  result. Fixes [#3](https://github.com/ed-fos/autocad-mcp/issues/3).
- `dismiss_dialog` cancels the modal dialog in front of AutoCAD. It only ever presses Cancel, or
  closes a dialog whose own close box works; it never presses OK. It leaves a dialog that is
  showing progress alone unless told to force it, and an optional `title` makes sure it cancels
  the dialog you meant.
- `acad_status` reports the product (`autocad`, `architecture` or `civil3d`), and whether the
  Civil 3D API and Vehicle Tracking are loaded. AutoCAD, AutoCAD Architecture and Civil 3D are the
  same acad.exe and all report "AutoCAD" in `PRODUCT`, so it reads the session's product id.
- The [aca-mvblock skill](skills/aca-mvblock/SKILL.md) builds AutoCAD Architecture multi-view
  blocks: a 1:1 3D model plus hidden-line 2D views, wired to the right display representations
  and view directions, with ACA's naming conventions.
- `Install.cmd` and `Uninstall.cmd` in the release zip. Double-click to install for the current
  Windows user, with no administrator rights: the add-in goes to
  `%APPDATA%\Autodesk\ApplicationPlugins` and the server to `%LOCALAPPDATA%\Nodal.AcadMcp\server`,
  for AutoCAD, AutoCAD Architecture and Civil 3D alike. An earlier install is replaced as a whole,
  and the files are unblocked, a step the manual install left to the user. It changes nothing
  while AutoCAD or an MCP client has the files open, offers to register the server with Claude
  Code when its command line is installed, and changes no AutoCAD setting or registry key.
  `Uninstall.cmd` removes both folders and the add-in's session files, and offers to remove the
  server from Claude Code.

### Fixed
- A command that opened a modal dialog, typed through `send_command` or `run_lisp`, left every
  later call waiting until a person closed the dialog, with no word of why. A call now answers
  `blocked_by_dialog` within about a second, naming the dialog and quoting its labels and
  buttons, and its queued work is taken back so it cannot run later. A palette or other window
  that was open before the dialog is never taken for it, and a dialog that only shows progress
  is waited out rather than reported. A `run_lisp` expression that opens a dialog answers
  `blocked_by_dialog` at its timeout, naming the dialog, instead of a bare `lisp_timeout`. When a
  dialog opens after a `run_lisp` expression has returned, the reply's `commandState` is `dialog` and its hint names the dialog.
  `cancel_command` and `run_lisp` point a dialog they cannot clear at `dismiss_dialog` instead
  of telling the agent to close it in AutoCAD. Refs [#3](https://github.com/ed-fos/autocad-mcp/issues/3).
- 22 tools were missing from clients that validate tool schemas, among them
  `checkpoint_drawing`, `plot_preview`, `check_drafting`, `create_viewport`, `validate_model`
  and `export_drawing_preview`: each had a free-text argument, or a list of them, with no
  description, which the schema advertised as `"description": null`, and such a client drops
  the whole tool without saying so. The schema no longer carries it, and the MCP server strips null members from every
  schema it forwards, so an older add-in is advertised correctly too. The same fix was made
  independently in the [E-RC fork](https://github.com/E-RC/autocad-mcp).
- Typed arguments sent as text (`"false"`, `"12.5"`, `"[1,2]"`), which a client may do for a
  tool that advertises no schema, are read as the value they spell instead of being refused or,
  in places, read as the default. Text that does not spell the expected type is still an error,
  and arguments that carry free text (code, names, notes) are never reread.
- `check_drafting` measured an end's distance to the chords it cut an arc into, so an end that
  landed exactly on a large arc was reported as a near miss and one touching a far arc piece was
  missed. It now measures to the arc itself for arcs and circles drawn flat in the XY plane. A
  tilted one is still measured to its chords.
- Civil 3D's autoloader skipped the bundle, whose manifest named only AutoCAD and AutoCAD
  Architecture.
- The release zip's self-contained server redistributed the .NET runtime without its licence
  and third-party notices. They are now beside it, as `dotnet-LICENSE.txt` and
  `dotnet-THIRD-PARTY-NOTICES.txt`.
- The DLLs and debug symbols in the release zip recorded the folder they were built in. Release
  builds from a git clone now record source paths as `/_/`.
- Windows PowerShell wrote a comment in the bundle manifest as garbled bytes, and the header of
  `deploy.ps1` still said the add-in does not load at startup.

### Changed
- The working rules every MCP client receives as server instructions now cover dialogs, temporary
  objects in `run_csharp`, 2D blocks, 3D content, sections and elevations, and Civil 3D. They
  also tell the agent never to send keystrokes, clicks or window messages to AutoCAD or its
  dialogs from outside the tools.

### Documented
- [Block authoring lessons](docs/block-authoring-lessons.md): where the numbers come from, 2D
  blocks built from lines and tangent arcs, shared edges, masks and draw order, block properties
  and base points, dynamic blocks through the Block Editor, 3D blocks, very complex geometry,
  materials, levels of detail, and multi-view blocks.
- The README covers Civil 3D and Vehicle Tracking, the new tools, and what `blocked_by_dialog`
  means. It also says plainly that there is no macOS version: AutoCAD for Mac has no .NET API,
  and AutoCAD Architecture and Civil 3D are Windows-only
  ([#2](https://github.com/ed-fos/autocad-mcp/issues/2)). Its install section starts with
  `Install.cmd` and keeps the manual steps, and says to choose Load Once when AutoCAD asks about
  the unsigned add-in. Its JSON client example now names the server `nodal-acad`, like the rest
  of the README, the installer and the status window, instead of `autocad`.
- NOTICE names Civil 3D and Autodesk Vehicle Tracking, says how the add-in uses each without
  redistributing either, lists what the release zip redistributes, and credits the Octicons
  GitHub mark the status window draws. The README credits its Civil 3D screenshot, and
  SECURITY.md gives the current tool count and every tool that runs an AutoCAD command.
- CONTRIBUTING covers building and testing the Civil 3D tools, the class-load rule for Civil 3D
  types, and the rules the installer scripts must follow (ASCII with CRLF, Windows PowerShell
  5.1 and ConstrainedLanguage mode).

## [0.3.2] - 2026-11-03

A status window and new ribbon icons. 159 tools, unchanged.

### Added
- A status window, opened by the ribbon's **Status** button or the `NODALMCP` command. It shows
  whether the bridge is listening, this session's address, uptime, tool count, AutoCAD
  Architecture state and add-in version, and how to connect an agent, with the server path and
  the Claude Code command to copy. It also lists anything that failed to load, and has **Start**
  and **Stop** and a link to the project on GitHub. It is modeless and updates the moment the
  bridge starts or stops, from any button or command. `NODALMCPSTATUS` still prints the status
  as text, for scripts and agents.

### Changed
- New ribbon icons: round badges with white glyphs that read on AutoCAD's light and dark themes
  alike, drawn at twice their pixel size so they stay sharp on high-DPI screens.
- The ribbon's **Start** and **Stop** are enabled only when they apply.

## [0.3.1] - 2026-11-03

A fix for AutoCAD without Architecture. 159 tools, unchanged.

### Fixed
- On vanilla AutoCAD 2027 the add-in loaded but registered nothing: no **Nodal MCP** ribbon
  panel, and `NODALMCPSTART` was an unknown command. One ACA module named an ACA type in a
  generic constraint. The runtime resolves that when the class loads, not when the method runs,
  so the class could not load where the ACA assemblies are absent. The error escaped the add-in's
  `Initialize`, and AutoCAD then drops the add-in's commands without a message. On vanilla
  AutoCAD all 159 tools now register, and the ACA tools answer `aca_unavailable`, as documented.
  Every release up to 0.3.0 had this fault.

### Changed
- Each tool module registers on its own, so a module that cannot load costs only its own tools
  instead of all of them. Anything that failed to load is listed by `NODALMCPSTART`,
  `NODALMCPSTATUS` and `acad_status` (`loadFailures`, empty when everything loaded).
- A unit test reads the add-in's source and fails when a generic constraint or a base type names
  an ACA type, so this cannot come back unnoticed. It runs in CI.

## [0.3.0] - 2026-10-30

Lessons from 2D drafting, mechanical and ACA modeling work, mostly about reaching the model
before it repeats a mistake, whether or not its MCP tools are loaded. 159 tools (80 AutoCAD,
79 AutoCAD Architecture), up from 151.

### Added
- Drafting tools whose geometry is pinned by unit tests:
  - `create_projection_symbol` draws the ISO 128-3 first- or third-angle symbol (in first angle
    the cone's large end faces the circles, the detail that is easy to draw backwards).
  - `create_slope_symbol` draws a roof pitch symbol above a roof line, with the run leg on top
    and the rise, read off the line's slope, beside the leg that drops to the roof.
  - `create_center_mark` and `create_centerline` add AutoCAD's associative centre marks and
    centrelines through the CENTERMARK and CENTERLINE commands.
- `check_drafting`: reports overlapping annotation (text, mtext, attributes, dimension and
  leader text), doubled lines, parallel slivers, and line ends that touch nothing but stop
  within a gap of another line, inside block references too. Read only.
- `read_pdf_page`: imports one PDF page between its own UNDO marks, returns its linework and any
  real text as coordinates, and undoes the import, so lengths and angles come from vectors
  instead of a measured picture. It checks the page number first, keeps raster images out of the
  source folder, and says when the lettering is SHX linework rather than text.
- `convert_roof_to_slabs`: turns an AEC Roof into one roof slab per face, with every hip, valley
  and ridge edge plumb and the eaves cut square, plumb or at a set angle, with an optional eave
  edge style. Separate roof slabs built through the API had square edges everywhere and would
  not miter.
- `tag_space`: anchors a room tag to a space, centred on its centroid and sized for the
  annotation scale.
- `validate_model` takes `openings`: every door, window and opening is checked for casework,
  furniture, mass elements, solids and blocks in the space in front of and behind it, from sill
  to head.
- Working rules for agents, each from a real mistake: connecting, saving, paper space,
  reading the source, drafting conventions (multileaders, origin, pitch and projection symbols,
  centre marks, elevation datums) and checks before reporting done. The MCP server sends them as
  its server instructions, the bridge serves them at `GET /_guide`, and `guide` prints them.
- A command-line mode in `Nodal.AcadMcp.Server.exe` for an agent without MCP tools:
  `call <tool> [json | @file | -] [--timeout s]`, `tools [name ...]`, `ping`, `guide`, `help`. It
  uses the same discovery and token as the MCP path, so nobody has to write an HTTP client, or
  fall back to driving AutoCAD over COM, which can crash it. It
  drops a result's base64 image, which is already on disk, and exits 0, 1 or 2 for worked, tool
  error and unreachable. With no arguments it is the MCP server, as before.
- `NODALMCPSTART` and `NODALMCPSTATUS` print how to connect an agent: the server exe, its
  command-line mode, the token header and instance file, `GET /_guide`, and never COM. That text
  is what people paste into their agent, and a bare URL answers 403.
- README: a "For AI agents: connecting" section at the top, the command-line client in the raw
  HTTP fallback, and `claude mcp add --scope user` in place of a project `.mcp.json`, which only
  works in its own folder once approved there.
- Drafting lessons: reading the source drawing (printed values beat measured ones, vector PDFs)
  and drafting conventions that are easy to get wrong. ACA lessons: styles and materials,
  anchoring openings, wall justification, slabs and roof slabs, room tags, mass elements,
  elevations, rendering, and the modeling choices to flag rather than make silently.

### Changed
- `export_drawing_preview`: every argument is optional. Without `handles` it frames every visible
  model-space entity and exports everything shown; `direction` takes a named view (`top`,
  `front`, `sw-iso` and so on) as well as a vector and defaults to `top`; `visualStyle` switches
  to one of the six built-in styles and back; `path` defaults to a temp file; and the PNG comes
  back as image content (`inline`, default true). `expectedDocument` is checked when given and
  otherwise the active drawing, saved or not, is previewed.
- `validate_model`: `expectedDocument` and `entities` are optional. Without `entities` it
  inventories model space (at most 2000 entities) with counts by type and layer; items may be
  plain handle strings as well as objects with expectations.
- `create_slab` and `create_roof_slab` keep arcs: a polyline's bulges, or a `bulges` list given
  with `points`, become arc edges through `SlabBase.ConvertToArcAt` instead of chords.
- `create_roof` builds any outline. Four-edge outlines are still one undo step; any other goes
  through ROOFCONVERT on a temporary polyline and then has its slope, plate height and overhang
  set on every edge, which is three undo steps, and the tool is classed accordingly.
- `run_lisp` waits up to 2 s for a 3D mouse's `SPACEMOUSEACTION` to finish instead of answering
  `busy`.

### Fixed
- `create_roof` failed on every boundary with "Operation is not valid due to the current state
  of the object". It built a new RoofProfile and added segments to it, which ACA 2027 refuses; it
  now fills in the roof's own profile.
- `export_drawing_preview` returned a blank image whenever it was given handles in any visual
  style but 2D wireframe. AutoCAD's `PNGOUT` renders a selection only in 2D wireframe (measured:
  Wireframe, Hidden, Conceptual, Shaded and Realistic each gave one flat colour). The view is
  still framed on the handles, but outside 2D wireframe everything shown in it is exported, and
  the result's `exported` says which.

### Documented
- SECURITY: what the command-line client, `GET /_guide` and the tools that run AutoCAD commands
  can and cannot do.
- README: the undo class of every multi-step tool, what the server adds (images and the working
  rules), and new known limitations (SHX lettering in PDFs, box-based overlap checks).
- [Validation status](docs/workflow-validation.md): the native checks run for this release.
- ACA lessons: roof slab edges and cuts, edge ids against indices (an index crashed AutoCAD),
  building roofs and slabs from roof faces, arc edges, room-tag scale, and an opening's frame.
  Drafting lessons: PDFIMPORTFILTER is a list of what to leave out, and SHX lettering imports as
  linework.

## [0.2.0] - 2026-10-20

151 tools (74 AutoCAD, 77 AutoCAD Architecture), up from 133.

### Added
- Ten tools for verified drawing checkpoints, native previews, model validation, project
  construct copies, style cloning, mass booleans, structural profiles and miters, MV blocks
  from solids, and native slab openings.
- Bounded input schemas for the new workflows, drawing identity guards, and persisted
  operation receipts for transactional authoring retries.
- A reusable ACA modeling skill, API lessons, pure regression tests and an opt-in native
  scratch-drawing regression suite.
- `cancel_command`: cancels a command left waiting at a prompt. It queues Ctrl+C twice with no
  Enter after it, then polls `CMDACTIVE` until it reads 0, re-sending for nested commands.
  `send_command` could not do this (see Changed).
- `run_csharp` takes an optional `prelude`: helper code compiled into the same method ahead of
  `code`, so a helper library no longer has to be pasted onto every snippet. Errors number
  prelude lines separately.
- `run_csharp` imports `Autodesk.AutoCAD.PlottingServices` by default. `PlotType` stays the
  `DatabaseServices` type through a using alias, so existing page-setup snippets still compile.
  With ACA loaded, `ContentType` now means the AutoCAD (MLeader) type instead of being an
  ambiguous reference (CS0104).
- [Drafting lessons](docs/drafting-lessons.md), the 2D counterpart of the ACA API lessons:
  annotative order of operations, multileader vertices, hatch pattern order, title-block fields,
  plotting to PDF, PDF import, viewport failures and crash-recovery practice.
- README: a raw HTTP fallback for driving the bridge without an MCP client, and a
  troubleshooting row for a server that is registered but shows no tools in Claude Code.
- Annotative drawings: `create_text`, `create_mtext`, `create_dimension` and `create_mleader` take
  `annotative` (default: the style's setting) and `annotationScale` (a scale name such as
  `1/4" = 1'-0"` or a factor such as `48`; default the current CANNOSCALE in model space, 1:1 in
  paper space), and sizes as plotted (`paperHeight`, and `paperWidth` for MText). An annotative
  object gets exactly that one scale context and comes out at plotted size × scale. `insert_block`
  gives an annotative block reference its scale context before creating its attributes, and each
  annotative attribute the same scale (a new attribute otherwise takes the current one, so a block
  inserted at another scale showed without it), so both come out at the right size in the same
  viewports. Results report the scale and the sizes used.
- `create_mleader`: `vertices` for bent leaders (bend points from the arrow toward the text) and
  `textAngle` (`horizontal` keeps the text level whatever the leader's slope).
- Seven sheet-production tools, so a drawing set no longer needs `run_csharp` for paper space:
  - `create_viewport` builds floating viewports from a named model view or a model point, at a
    scale given as `1/4" = 1'-0"`, `1:48` or a factor, with lock, layer and annotation scale. It
    enforces the call pattern that avoids AutoCAD 2027's paper-space hang and crash: the layout
    switch, the creation (viewports off) and turning them on each get their own commit, and it
    never erases anything. It is classed `tool-defined` for undo and reports its commits.
  - `set_page_setup` sets device, media (canonical or display name), plot area, scale, rotation,
    centring or origin, plot style table and lineweight options on one or more layouts, and
    returns the settings before and after (templates often carry a 90° rotation and an offset
    origin).
  - `plot_layouts_to_pdf` writes one PDF per sheet from a file-name pattern and/or one combined
    set, in the foreground, restoring `BACKGROUNDPLOT` and the current layout afterwards.
  - `plot_preview` plots a layout, a window of it, or a model-space window and returns a PNG at a
    chosen pixel size and crop, with plot styles and lineweights. The PDF is rasterised in-process
    with Windows' own PDF renderer; no extra package.
  - `get_drawing_properties` / `set_drawing_properties` read and write DWGPROPS, custom
    properties included, and re-evaluate fields; `set_field_text` puts a field expression such
    as `%<\AcVar CustomDP.ProjectName>%` into MText, text or attributes and reports whether it
    resolved.
- The MCP server passes an `image` in a tool result on as image content, so the model can look at
  a preview.

### Changed
- An argument supplied with the wrong JSON type is now a `bad_argument` error for **optional**
  arguments too, instead of silently falling back to the default (for example `"write": "false"`
  as a string used to commit a `run_csharp` write). Wrong-typed items in arrays and point
  coordinates are reported by index instead of being dropped, so `[10, "20", 0]` no longer
  becomes the point (10, 0, 0). Integral numbers such as `50.0` are accepted where an integer is
  expected.
- A request body that is valid JSON but not an object is rejected as `bad_json`.
- `run_csharp` runtime errors say where they happened. The `script_error` message names the
  library call that threw and the snippet line, e.g. `eInvalidInput (thrown by
  Hatch.set_PatternAngle, called from Ha() at prelude line 30, reached from line 12)`. `detail`
  lists the frames. It used to be the bare message and the exception type. Snippets are compiled
  with a portable PDB and `#line` directives so frames carry snippet lines. Compile errors in
  `usings` or after the snippet's last line are now labelled as such instead of getting a
  miscounted line number.
- `send_command` with `mode: 'command'` is refused with `unsupported_mode` and an explanation.
  It used to fail with a bare `eInvalidInput`: `Editor.Command` needs a command context, and
  tool calls never run in one. The default mode no longer attempts it first.
- `send_command` refuses cancel keystrokes (`^C`, `^C^C`, Ctrl+C or Esc characters) and points to
  `cancel_command`. Caret notation was typed literally, and a real Ctrl+C was followed by the
  Enter that ends every queued line. Verified in AutoCAD 2027: with LINE pending, Ctrl+C twice
  plus Enter cancelled LINE and then restarted ZOOM, the last command, which is the `'ZOOM` a
  stuck `-INSERT` turned into in the drawing session. The same bytes without the Enter cleared it.
- `run_lisp` says when the expression left a command waiting at its prompt. A `(command ...)`
  given too few inputs used to return a plain success while every later call answered `busy`.
  After the expression returns, the add-in reads `CMDACTIVE` and `CMDNAMES` on the next idle
  tick; if a command is active the reply adds `commandState: "pending"`, `pendingCommand` (for
  example `"-INSERT"`), `cmdActive` and a hint to call `cancel_command`. A `lisp_error` carries
  the same hint as its `detail`. The read waits at most 1 s, because a drag prompt may hold off
  AutoCAD's idle loop; past that the reply says `commandState: "unknown"` instead of hanging.
  An idle command line adds nothing to the reply. Verified in AutoCAD 2027 with LINE and
  `-INSERT` left pending.

### Removed
- The `Application.Invoke` implementation of `run_lisp` in `EscapeTools`. It was always replaced
  at registration by the `LispBridge` one, could not reach AutoLISP, and its description wrongly
  said `(command ...)` fails from `run_lisp`.

### Fixed
- Annotative styles gave wrong sizes. AutoCAD does not carry a style's annotative flag over to
  DBText, MText or dimensions made through the API, so they came out non-annotative, and 3/32"
  text was 3/32" tall in model space at 1/4" = 1'-0" instead of 4.5". An annotative block
  reference had no scale context, so it and its attributes showed at definition size.
- `create_mleader` without `textHeight` used TEXTSIZE, not the style's text height its
  description promised.
- `insert_block` reports the reference's actual scale factors; an annotative block's include the
  annotation scale (`scale` 2 at 1/4" = 1'-0" is 96).
- `list_viewports`, `get_layout` and every viewport read-back returned only `{handle, error:
  "eNotImplementedYet"}` on AutoCAD 2027, because `Viewport.PlotStyleSheet` throws there for every
  viewport. That one property is now guarded, so the rest of each viewport's state comes back.
- A string argument sent as an object now says what it got, and recognises the shape Windows
  PowerShell's `ConvertTo-Json` produces for `Get-Content` output (`{"value": ..., "PSPath": ...}`)
  with a hint naming the fix.
- Attribute values and property-set text values given as objects or arrays are rejected instead
  of being stored as their raw JSON.
- A request body over the bridge's 16 MB limit now gets HTTP 413 with a `payload_too_large` error
  giving the size sent and the limit, instead of the connection closing with no reply ("The
  underlying connection was closed unexpectedly"). A malformed `Content-Length` is a 400
  `bad_request` instead of being read as zero. A caller without the session token still gets the
  same terse 403 whatever it sent, and a refused body is now drained rather than read into memory.
- Convert `run_csharp` results before the native transaction and main-thread scope end.
- Retrieve long LISP programs through a short callback token; serialize evaluations,
  convert native return values on the callback thread, and discard late timeout callbacks.
- Propagate command-context dispatch failures and keep a cached offline diagnostic tool
  useful after the bridge reconnects.
- `deploy.ps1 -Package` puts only the current add-in payload in the release zip. It copied the
  whole local bundle, so an older `Contents\<stamp>` folder that a running AutoCAD kept locked
  went into the zip as well.

### Documented
- `run_csharp`: two AutoCAD 2027 paper-space viewport failures, both reproduced through the tool,
  with the call pattern that avoids them. Making a layout current in the same call that erased
  viewports already on it hangs AutoCAD. Setting `Viewport.On = true` on a viewport created in
  the same call crashes it intermittently, either when the call commits or at a later
  `LayoutManager.CurrentLayout` switch in the same call. The description also lists the snippet
  pitfalls the drawing session hit: `doc` is a parameter (CS0136), and
  `DBDictionary.Cast<DBDictionaryEntry>()` throws once enumerated.
- `run_lisp`: `(command ...)` works, because the expression runs at the drawing's command line. The
  description now says so and gives its limits: a command left waiting for input stays at its
  prompt (use `cancel_command`), and a dialog or `(pause)` waits for a person.
- Contributing and the native regression README: a second AutoCAD on the same desktop is not
  isolated from a hang in the first. Close every other AutoCAD first, use 15 s timeouts, and kill
  the test instance on timeout.

## [0.1.0] - first release

Initial release. 133 tools across AutoCAD and AutoCAD Architecture.

### Added
- 63 AutoCAD tools: entities, blocks, annotation, layouts and selection, 3D solids, and the
  `run_csharp` / `run_lisp` / `send_command` escape hatches.
- 70 AutoCAD Architecture tools: walls, doors, windows, openings, spaces, slabs, roofs, mass
  elements and groups, column grids, layout grids, structural members, curtain walls, window
  assemblies, railings, stairs, property sets, and generated sections and elevations.
- Per-session authentication on the in-AutoCAD bridge, with `Host` / `Origin` /
  `Content-Type` validation against browser CSRF and DNS rebinding.
- Undo classification (`single-step` / `tool-defined` / `not-undoable`) surfaced to the model,
  so a tool that is not one Ctrl+Z is never advertised as one.
- Automatic instance discovery: the MCP server locates a running AutoCAD through a per-user
  instance file, so start order does not matter and a second AutoCAD takes an ephemeral port
  instead of silently losing the bridge.
- Test suite covering the admission control in front of the code-execution tools.

### Security
- The bridge is opt-in per session: the add-in loads at AutoCAD startup so its commands and
  ribbon exist, but opens no socket until you click **Start** or type `NODALMCPSTART`.
- `set_system_variable` refuses `SECURELOAD`, `TRUSTEDPATHS`, `TRUSTEDDOMAINS`,
  `ACADLSPASDOC`, `LISPSYS`, `AUTOLOAD` and `SECUREREMOTEACCESS`, which govern what AutoCAD
  will load and persist beyond the session.
- See [SECURITY.md](SECURITY.md) for the threat model, including support-path persistence.
