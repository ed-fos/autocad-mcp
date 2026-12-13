# Workflow validation status

## 0.3.3, block authoring, Civil 3D and dialogs, AutoCAD 2027, ACA 2027 and Civil 3D 2027, 2026-12-12 to 2026-12-15

Each product was started on its own in a disposable instance, with no other AutoCAD open, with 15-second timeouts. These checks ran on the deployed bundle of a build with the release's tools, before the installer was added and before the `cancel_command` and `run_lisp` dialog hints were changed to name `dismiss_dialog`:

- Vanilla AutoCAD 2027. 185 tools and no load failures; `acad_status` reports `productKind: autocad`. `create_block` refused a multileader whose content is the block being defined and a dimension that uses it as an arrowhead, and built a block from the same multileader under another name. `create_wipeout` refused a circle tilted out of the XY plane and masked a flat one. With the Properties palette open, `STYLE` typed through `send_command` made the next call answer `blocked_by_dialog` within about a second, naming Text Style and quoting its labels and buttons; `dismiss_dialog` cancelled it and the next call ran. A `run_lisp` expression that opened the dialog answered `blocked_by_dialog` at its timeout, and one that queued it for after it returned answered with `commandState: dialog`. A .NET Open File dialog (the Windows common item dialog) was reported as waiting, not working, and cancelled. The zip's own server answered `ping` and listed 185 tools.
- ACA 2027 (Aec Model template). 185 tools, `productKind: architecture`. `create_elevation` of a solid; `refresh_section` through the model-space line, and through a copy of the line and its result inside a block definition. With the Styles Browser open, the Generate Section/Elevation dialog of `2DSECTIONRESULTUPDATE`, the dialog behind [#3](https://github.com/ed-fos/autocad-mcp/issues/3), was reported and cancelled.
- Civil 3D 2027 (Imperial NCS template). 185 tools, `productKind: civil3d`. `create_tin_surface` with the drawing's default style, `get_surface_elevations` (an interpolated point and a point outside reported as such), `civil_status`, and `vehicle_tracking_status` with Vehicle Tracking loaded.

On release-candidate builds, in the same kind of instance: the three `aca-mvblock` examples built in ACA with `Own(...)` releasing every temporary object, a script that failed part way released what it had made, and AutoCAD stayed up through forced garbage collection; block, material and interference tools ran in vanilla AutoCAD and ACA, and the alignment, profile and point tools in Civil 3D.

The installer in the release zip, run on a sandbox profile (APPDATA, LOCALAPPDATA and USERPROFILE redirected to a folder whose name has a space) from the zip extracted to a folder whose name has a space and an ampersand, every file marked as downloaded: a fresh install left no installed file marked; a reinstall replaced both folders whole; a file held open in the server folder, during an install and during an uninstall, stopped it with every file of the earlier install in place; AutoCAD (a stand-in process) or the installed server running stopped it before anything was copied; `Install.cmd` and `install.ps1` run outside the extracted zip each gave the extract advice; a destination that was not an earlier install was left alone; install, reinstall and uninstall worked in ConstrainedLanguage mode; of twelve pairs of runs started together, one of each pair ran and the other was told to wait; a lock left by a closed window was taken over. With a stand-in for npm's `claude.cmd`, it registered the server, recognised its own entry on the next run, left an entry that runs another copy alone unless told yes, and did not hand a path with `&` to the batch file.

The release zip itself, installed with its `install.ps1` into the plug-in folder (the server into a folder other than the usual one), then loaded in vanilla AutoCAD, ACA and Civil 3D, each started on its own and allowed with Load Once: `productKind` `autocad`, `architecture` and `civil3d`, 185 tools and no load failures in each, and the zip's server listed 185 tools. Civil 3D reported Vehicle Tracking loaded with 122 commands and built and sampled a TIN surface; ACA created a mass element; vanilla AutoCAD drew a line, `check_drafting` passed it, and an ACA tool answered `aca_unavailable`.

Not tested: listing Vehicle Tracking objects in a drawing that has some, and a dialog that shows progress. 409 unit tests pass.

## 0.3.2, status window and ribbon, AutoCAD 2027 and ACA 2027, 2026-11-03

In a disposable vanilla AutoCAD 2027 and a disposable ACA 2027, each started on its own from the release zip's bundle and server:

- The 0.3.1 checks again: 159 tools, no load failures, the plain tools, and `aca_unavailable` from every ACA module on vanilla, with the ACA tools running in ACA.
- Ribbon: Start, Stop and Status present with the new icons on the dark and the light theme; Start disabled and Stop enabled while the bridge listens, the reverse once it stops.
- Status window from the Status button's command, `NODALMCP`: one window however often it is opened. Its Stop and Start buttons stopped and restarted the bridge (instance file removed, then written with a new token), and the window, the ribbon and `acad_status` agreed after each. A typed `NODALMCPSTOP` updated the open window at once. Copy path put the server path on the clipboard. Close closed it.

## 0.3.1, native checks on AutoCAD 2027 and ACA 2027, 2026-11-03

Each product was started on its own in a disposable instance, with no other AutoCAD open, through the deployed add-in and the server's command-line mode, with 15-second timeouts:

- Vanilla AutoCAD 2027 (`/product ACAD`). Before the fix: the add-in DLL loaded, but `NODALMCPSTART` was an unknown command and there was no ribbon panel. After: the bridge opened from a startup script; 159 tools and no load failures in `acad_status`, `tools` and `NODALMCPSTATUS`; the ribbon panel on the Add-ins tab; every top-level class in the add-in loaded. Lines, circles, text, `query_entities`, the projection symbol, a centre mark, `check_drafting`, `validate_model`, `export_drawing_preview`, `run_lisp` and `run_csharp` all worked. One read-only or mutating tool from each ACA module answered `aca_unavailable`.
- ACA 2027 (Aec Model template). The same checks, with the ACA tools running instead. `create_curtain_wall`, `create_window_assembly` and `create_railing` resolved the Standard style through the changed style lookup, and an unknown style was refused with `style_not_found`. The 0.3.0 checks below (roofs and slabs from roofs, arc slabs, tags, openings, symbols, `check_drafting`, `read_pdf_page`) gave the same results.
- The same two runs from the release zip's bundle and server.

## 0.3.0, native checks on ACA 2027, 2026-10-30

Each was run in a disposable ACA 2027 instance, started from the Aec Model (Imperial Ctb) template with no other AutoCAD open, through the deployed add-in and the server's command-line mode, with 15-second timeouts:

- Command-line mode: `ping`, `tools`, `tools <name>`, `call` with `@file`, `guide`, and the exit codes for a tool error and for no bridge. `GET /_guide` answers with the token and refuses without it. `NODALMCPSTART` and `NODALMCPSTATUS` print the connection note. Through MCP stdio, `initialize` returns the server instructions and a preview comes back as image content.
- `export_drawing_preview`: no arguments on an unsaved drawing; entities on a layer that is off left out of the framing; named views and vectors; a kept path; an unknown view and a wrong `expectedDocument` refused. Visual style and view restored after every call. With handles, Wireframe, Hidden, Conceptual, Shaded and Realistic each gave a blank image before the fix and a rendered one after.
- `validate_model`: inventory without `entities`, handle strings mixed with expectations, a failing expectation, and three malformed items refused. With `openings`, a box between the sill and head in front of a window was flagged; boxes below the sill and beside the opening were not.
- `create_roof`: a rectangle built directly, an L-shape through ROOFCONVERT, both at 30° with 120 in plate height and 18 in overhang. `convert_roof_to_slabs`: four and six slabs; every hip, valley and ridge edge plumb; eaves square, or plumb at +15°; rendered with clean hips and a valley.
- `create_slab` with `bulges` and from a polyline with an inward arc: one arc edge each, volumes 51,543 and 39,604 against 43,200 for the rectangle.
- `tag_space`: tags on the space's centroid, 39 by 32 in at 1/8" = 1'-0", and offset at 1/4" = 1'-0".
- `create_projection_symbol` (first and third angle), `create_slope_symbol` (roofs rising either way, and a level line refused), `create_center_mark`, `create_centerline`, checked on a plot.
- `check_drafting` on planted faults: one annotation overlap, one doubled line, the slivers beside a line 0.2 in off, and a line stopping 0.4 in short; a cleanly joined corner was not reported.
- `read_pdf_page` on a 10-page vector PDF: page 2 read at 24 by 18 in, with linework and the SHX-lettering note; the drawing held the same entities afterwards; page 99 refused with the page count. Line angles from the vectors matched the printed bearing to 0.001°.

The Python regression suite in `tests/integration` was not run for this release.

## Development validation on ACA 2027, 2026-09-26

- Full solution builds against the installed ACA SDK: zero errors; 12 existing Autodesk/reference and obsolete-API warnings.
- Add-in builds with ACA/Roslyn installation paths unavailable: zero errors. This confirms the new ACA handlers retain conditional compilation.
- All 48 pure tests pass, including argument rejection, schema serialization, operation fingerprints, units and shared miter-plane math.
- The reusable skill passes the skill validator; the native regression runner passes Python syntax compilation.

Native scratch tests passed long and malformed LISP handling, subsequent-call recovery, deferred native result enumeration, style cloning, identical operation replay, conflicting operation rejection, mass subtraction with expected volume and void/material probes, profile conversion, miter path creation, and adding/removing slab holes with expected loop counts and net area.

Native testing exposed two issues that were corrected: the command-context wrapper itself made a busy check reject checkpoints, and eagerly regenerating a new MV reference threw `eNotApplicable`. A separate synthetic project test confirmed `ProjectFile.CopyFrom` plus `AddConstruct(..., Copy)` works; `Project.CopyFile` did not copy that fixture.

## Still open from the development validation of 2026-09-26

The complete native suite has **not** passed on the final revision. The test host produced an error report during shutdown, and later desktop automation could not activate its window. The shutdown cause has not been established. No crash data was uploaded and no existing project drawing was used as a fixture.

Run `tests/integration/workflow_regression.py` in a fresh, accessible ACA session, including its optional project fixture. In particular, verify the corrected checkpoint/save/readback path, PNG export and view restoration, MV replacement with nonuniform scale, and the complete typed project-copy operation. Inspect the exported PNG. Reopen the saved drawing and verify operation receipts before repeating an interrupted mutation. Test cancellation and a clean session shutdown as well.

Do not present these changes as a confirmed fix for a particular AutoCAD crash. The releases above were checked natively as their sections say. No section records the full Python suite passing.
