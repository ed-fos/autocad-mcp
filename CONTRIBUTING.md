# Contributing

Thanks for looking. Setting expectations honestly up front, because this is a one-person
project and I would rather be clear than polite:

- **This is not a staffed project.** I maintain it alongside commercial work. Issues and PRs
  may sit for a while. That is not disinterest, it is capacity.
- **Bug reports are genuinely useful**, especially "this tool produced the wrong geometry" or
  "this crashed AutoCAD", with the drawing state and the exact call.
- **Large unsolicited PRs are risky** for both of us. Open an issue first so we can agree the
  shape before you spend the time.

## Ground rules for changes

### Security-sensitive code

`HttpRequestGuard`, `HttpBridge` and the escape hatches in `EscapeTools` / `CSharpBridge` /
`LispBridge` sit in front of arbitrary code execution. For anything touching those:

- The tests in `tests/Nodal.AcadMcp.Tests/HttpRequestGuardTests.cs` are the contract. If a
  change makes one fail, the change is wrong until proven otherwise.
- Do not weaken the token, `Host`, `Origin` or `Content-Type` checks for convenience. Read
  [SECURITY.md](SECURITY.md) first - each one is there for a specific, named attack.
- New tools that execute caller-supplied code must declare `UndoKind.ToolDefined` or
  `UndoKind.NotUndoable`. Advertising something as a single Ctrl+Z when it is not is the kind
  of bug that costs someone a drawing.

### AutoCAD API rules

- **Everything touches AutoCAD on the main thread.** Go through `Acad.Read` / `Acad.Write`,
  which marshal via `Application.Idle`. Calling the AutoCAD API from a worker thread is an
  immediate hard crash, not a race you will notice in testing.
- `Acad.Write` locks the document and commits once, which is what makes a tool one undo step.
  If you cannot use it - as `run_lisp` and `send_command` cannot, because LISP and commands
  drive their own transactions - say so in the tool's undo classification.
- Dispose what you own, and nothing AutoCAD owns.

### Describing tools

Tool descriptions are the API documentation, because they are what the model actually reads.
Name every argument in `camelCase`, give units and defaults, and state which arguments are
mutually exclusive. The input schema is deliberately permissive; the description carries the
contract.

### ACA API notes

Several ACA modules carry long comments recording what the declared API surface does and does
not support - which creation sequences are verified, which members are ambiguous, and why
certain features are not implemented. Keep those current. They are the most valuable
documentation in the repository, and they exist because this API is thinly documented.

## Building

```bash
dotnet build Nodal.AcadMcp.slnx -c Release
dotnet test tests/Nodal.AcadMcp.Tests
powershell -ExecutionPolicy Bypass -File deploy.ps1
```

The add-in compiles without AutoCAD installed (the core API comes from NuGet), but the ACA
tools, the Civil 3D tools and `run_csharp` are compiled out, because those references are probed
from the AutoCAD install directory. So CI can syntax-check the plain AutoCAD half and nothing
more. Anything touching the 80 ACA tools has to be built and tested on a machine with AutoCAD
Architecture 2027, and anything touching the 14 Civil 3D tools on one with Civil 3D 2027. The
Civil 3D build needs the ACA references too, because Civil 3D's classes derive from the AEC base
classes; one machine with both products installed builds everything.

`deploy.ps1 -Package` puts `installer/Install.cmd`, `Uninstall.cmd` and `install.ps1` at the top
of the release zip. Keep them ASCII with CRLF line endings and no byte-order mark (the packaging
step checks the bytes and refuses anything else). `install.ps1` must run on Windows PowerShell 5.1
and in ConstrainedLanguage mode, which AppLocker and WDAC apply to downloaded scripts: use
cmdlets rather than methods on .NET types. Rename folders with `Rename-Item`, not `Move-Item`:
when a file inside is open, Windows PowerShell's `Move-Item` moves what it can and leaves the
rest, which splits an install in two.

The DLL built there is also the one that runs on vanilla AutoCAD, where the ACA and Civil 3D
assemblies do not exist, and on AutoCAD Architecture, where the Civil 3D ones do not. Naming an
ACA or Civil 3D type inside a method is safe: the runtime resolves it only when that method runs,
and the tools call `AcaSupport.Require()` or `ProductSupport.RequireCivil()` first. Naming one
where the class itself needs it is not, because then the class cannot load and none of its tools
register. That means no such type in a generic constraint (`where T : AecSomething`), as a base
type, or as the type of a field when it is an enum or struct. The classes the compiler writes for
you count too: a lambda's closure, an `async` method's state machine and a record carry their
captured variables and members as fields, so keep product types out of the lambdas a module
registers its tools with, and out of `async` methods and records. Constrain to
the AutoCAD base type (`DBObject`, `Entity`), check the product type with `is` inside the method,
and keep the typed code in methods marked `[MethodImpl(MethodImplOptions.NoInlining)]`.
`AcaLoadSafetyTests` checks constraints and base types for both `Autodesk.Aec` and
`Autodesk.Civil`; only a run in each product catches the rest.

## Testing against a live AutoCAD

**A second AutoCAD on the same desktop is not isolated from the first.** A throwaway test
instance once hung inside `LayoutManager.CurrentLayout`, and another AutoCAD on the same
desktop, a separate process with real work open, stopped responding and was lost with it.
So, for any test that drives a real AutoCAD:

- **Close every other AutoCAD first**, after saving its work. "It's a different process" is not
  protection.
- Give every call to the test instance a **15-second timeout**, and **kill the test instance** on
  timeout rather than waiting to see whether it recovers. A hang inside AutoCAD does not end by
  itself, and the bridge cannot interrupt it.
- Keep the test instance's file out of `%LOCALAPPDATA%\Nodal.AcadMcp\instances` (or stop every
  MCP client) so nothing else picks the test session up as the newest bridge.
- Back up the installed bundle before deploying a test build, and restore it byte-for-byte
  afterwards.
- Test in vanilla AutoCAD and Civil 3D as well as ACA: `acad.exe /product ACAD`, or
  `/product C3D` with Civil 3D's profile, on a machine that has them. `NODALMCPSTATUS` and
  `acad_status` should report 185 tools and no load failures in each.
- A modal dialog in the test instance blocks every tool: the call answers `blocked_by_dialog`
  with the dialog's text. Never accept a licence, sign-in or data-collection dialog from a test
  script; leave those to a person.

## Licence

Contributions are accepted under [Apache-2.0](LICENSE), the same licence as the project.
