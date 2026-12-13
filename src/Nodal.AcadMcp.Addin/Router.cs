using System.Text.Json;
using Nodal.AcadMcp.Contracts;

namespace Nodal.AcadMcp.Addin;

internal delegate Task<object?> ToolHandler(JsonElement args);

/// <summary>Name -> handler dispatch table. Tool modules register into this at load.</summary>
internal static class Router
{
    private static readonly Dictionary<string, (ToolDescriptor Desc, ToolHandler Handler)> Tools =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Registers a tool whose undo behaviour is the default: one commit through Acad.Write, so
    /// Ctrl+Z takes the whole call back. Every typed tool is in this category.
    /// </summary>
    internal static void Register(string name, string description, bool mutating, ToolHandler handler) =>
        Tools[name] = (new ToolDescriptor(name, description, mutating), handler);

    /// <summary>
    /// Registers a tool that has to state its own undo behaviour - the escape hatches, which run
    /// caller-supplied code or write state that is not on the undo stack at all. The MCP server
    /// turns this into the reversibility sentence the model reads, so it must be honest.
    /// </summary>
    internal static void Register(string name, string description, bool mutating, string undo, ToolHandler handler) =>
        Tools[name] = (new ToolDescriptor(name, description, mutating, undo), handler);

    internal static IReadOnlyList<ToolDescriptor> List() =>
        Tools.Values.Select(t => t.Desc).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();

    internal static void Register(string name, string description, bool mutating, string undo,
        JsonElement schema, ToolHandler handler) =>
        Tools[name] = (new ToolDescriptor(name, description, mutating, undo) { InputSchema = schema.Clone() }, handler);

    private const int FirstLookMs = 600;
    private const int LookEveryMs = 400;

    /// <summary>
    /// While a call has work waiting for the idle loop, looks for a modal dialog in front of
    /// AutoCAD. One seen twice in a row is not a flicker: the waiting work is taken back and
    /// fails with <see cref="ModalDialogs.Code"/>, so the call ends now and nothing runs later.
    /// Work that has already started is left alone; a dialog it opened itself is its own to
    /// report. A progress window is not a dialog waiting for anyone: AutoCAD is working behind
    /// it and the call goes on waiting, as it would for any long command. Ends when the call does.
    /// </summary>
    private static async Task WatchForDialog(Task call, MainThread.CallScope scope)
    {
        try
        {
            var seen = 0;
            var wait = FirstLookMs;
            while (true)
            {
                await Task.WhenAny(call, Task.Delay(wait)).ConfigureAwait(false);
                if (call.IsCompleted) return;
                wait = LookEveryMs;

                if (!scope.AnyWaiting || DialogWatch.Blocking() is not { Working: false } dialog) { seen = 0; continue; }
                if (++seen < 2) continue;

                scope.AbandonWaiting(partWay => new AcadMcpException(ModalDialogs.Code,
                    ModalDialogs.Message(dialog.Title, partWay), ModalDialogs.Hint(dialog.Text, dialog.Buttons)));
                seen = 0;
            }
        }
        catch
        {
            // The watcher must never take a call down; without it the call simply waits, as before.
        }
    }

    internal static async Task<ToolEnvelope> Invoke(string name, JsonElement args)
    {
        if (!Tools.TryGetValue(name, out var entry))
            return ToolEnvelope.Failure("unknown_tool", $"No tool named '{name}'.",
                "Call GET _tools for the available surface.");

        try
        {
            // Some clients send typed arguments as text: every argument when the tool advertises
            // no typed schema, and now and then a list even when it does. Reread the ones with a
            // single meaning before the tool sees them. See ToolArgs for what is and is not reread.
            if (entry.Desc.InputSchema is { } schema)
            {
                args = ToolSchema.Coerce(args, schema);
                var error = ToolSchema.Validate(args, schema);
                if (error is not null) return ToolEnvelope.Failure("bad_argument", error);
            }
            else
            {
                args = ToolArgs.UnwrapJsonText(args);
            }
            // A modal dialog stops the idle loop every tool runs on. Watch for one while this
            // call waits, so it answers with the dialog's name instead of waiting for a person.
            DialogWatch.Observe();
            var scope = MainThread.BeginCall();
            var call = entry.Handler(args);
            _ = WatchForDialog(call, scope);
            try
            {
                var result = await call.ConfigureAwait(false);
                return ToolEnvelope.Success(result);
            }
            finally
            {
                // Note what the call left on screen (a palette it opened, say), so that window is
                // not taken for a dialog that opens later.
                DialogWatch.Observe(force: true);
            }
        }
        catch (AcadMcpException ex)
        {
            return ToolEnvelope.Failure(ex.Code, ex.Message, ex.Detail);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception ex)
        {
            // AutoCAD's own exception type carries an ErrorStatus worth surfacing verbatim.
            return ToolEnvelope.Failure("autocad_error", ex.Message, ex.ErrorStatus.ToString());
        }
        catch (Exception ex)
        {
            return ToolEnvelope.Failure("internal_error", ex.Message, ex.GetType().FullName);
        }
    }
}
