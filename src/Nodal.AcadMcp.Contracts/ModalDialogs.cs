namespace Nodal.AcadMcp.Contracts;

/// <summary>One top-level window of the AutoCAD process, as the add-in reads it from Win32.</summary>
public readonly record struct WindowInfo(long Handle, long Owner, bool Visible, bool Enabled, string Title, string ClassName);

/// <summary>
/// Deciding whether a modal dialog is what keeps AutoCAD from running tools.
///
/// Every tool reaches AutoCAD through its idle loop, and a modal dialog stops that loop: a command
/// that opens one (many do, when typed without the hyphen form) leaves every later call waiting
/// for a person. The add-in can still see the dialog from its own listener thread, so instead of
/// waiting it reports the dialog and offers to cancel it. The decision is kept here, away from
/// Win32, so it can be tested: the add-in only supplies the window list.
/// </summary>
public static class ModalDialogs
{
    /// <summary>The error code of a call refused because a dialog is open.</summary>
    public const string Code = "blocked_by_dialog";

    /// <summary>The window class of a standard Windows dialog box.</summary>
    public const string DialogClass = "#32770";

    /// <summary>The window class of a standard Windows progress bar.</summary>
    public const string ProgressClass = "msctls_progress32";

    /// <summary>
    /// Whether a window class is a progress bar: the Windows control itself, or a .NET one built
    /// on it (WinForms registers "WindowsForms10.msctls_progress32.app..."). A WPF progress bar
    /// has no window of its own and cannot be seen this way.
    /// </summary>
    public static bool IsProgressBar(string className) =>
        className.Contains(ProgressClass, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a dialog is showing work in progress rather than waiting for an answer: a plot or
    /// publish job, a long regeneration. It has a progress bar that has not reached its end, and
    /// it closes by itself. Nothing is waiting for a person, so a call behind it should wait too,
    /// and cancelling it would stop work that is going well. The add-in passes only the bars that
    /// count: not one built into a toolbar or address bar (a file dialog has one), and not one
    /// that has reached its end and waits for its Close button.
    /// </summary>
    public static bool IsWorking(IEnumerable<string> progressBarClasses) => progressBarClasses.Any(IsProgressBar);

    /// <summary>
    /// The dialog that blocks the main window, or null when nothing does.
    ///
    /// A modal dialog disables its owner, and nothing else does: palettes, the status window and
    /// other modeless windows leave the main window enabled. So an enabled main window means no
    /// modal dialog, whatever else is on screen. With the main window disabled, the dialog is the
    /// window the main thread has active when that is not the main window itself; failing that, a
    /// standard dialog box the main window owns; failing that, the first other window it owns.
    /// <paramref name="windows"/> is in z-order, topmost first, as EnumWindows returns it.
    ///
    /// A modal dialog leaves modeless windows enabled too, and a person can click one while the
    /// dialog is up, which makes it the active window. <paramref name="modeless"/> is the set of
    /// windows that were already on screen the last time the main window was seen enabled: they
    /// were there before the dialog, so none of them is the dialog. With no such set (null: none
    /// was ever taken), an active window counts first only when it is a standard dialog box; an
    /// owned standard dialog box comes before any other active window, which may be a palette.
    /// </summary>
    public static WindowInfo? FindBlocking(long mainWindow, bool mainEnabled, long activeWindow,
        IReadOnlyList<WindowInfo> windows, IReadOnlySet<long>? modeless = null)
    {
        if (mainEnabled || mainWindow == 0) return null;

        var usable = windows
            .Where(w => w.Handle != mainWindow && w.Visible && w.Enabled && modeless?.Contains(w.Handle) != true)
            .ToList();
        if (usable.Count == 0) return null;

        foreach (var window in usable)
            if (window.Handle == activeWindow && (modeless is not null || window.ClassName == DialogClass)) return window;

        var owned = usable.Where(w => OwnedBy(w, mainWindow, windows)).ToList();
        foreach (var window in owned)
            if (window.ClassName == DialogClass) return window;
        if (modeless is null)
            foreach (var window in usable)
                if (window.Handle == activeWindow) return window;
        return owned.Count > 0 ? owned[0] : null;
    }

    /// <summary>Whether the window's chain of owners reaches <paramref name="mainWindow"/>.</summary>
    private static bool OwnedBy(WindowInfo window, long mainWindow, IReadOnlyList<WindowInfo> windows)
    {
        var owner = window.Owner;
        for (var depth = 0; owner != 0 && depth < 16; depth++)
        {
            if (owner == mainWindow) return true;
            var next = 0L;
            foreach (var candidate in windows)
                if (candidate.Handle == owner) { next = candidate.Owner; break; }
            owner = next;
        }
        return false;
    }

    /// <summary>
    /// What a refused call says: which dialog is open, and whether the call had done anything
    /// before the dialog stopped it (<paramref name="partWay"/>), since the caller has to know
    /// whether to look at the drawing before trying again.
    /// </summary>
    public static string Message(string title, bool partWay = false) =>
        $"AutoCAD is showing a dialog ({Name(title)}) and runs no tool until it closes. "
        + (partWay ? "This call stopped part way: check the drawing before repeating it." : "This call did nothing.");

    /// <summary>The advice that goes with <see cref="Message"/>, with the dialog's own words when it has any.</summary>
    public static string Hint(IReadOnlyList<string> text, IReadOnlyList<string> buttons)
    {
        var hint = "Call dismiss_dialog to cancel it, or ask the user to answer it. To avoid it, use a typed tool, "
                 + "or the command's hyphen form (-PLOT, -LAYER) with FILEDIA 0.";
        if (text.Count > 0) hint += " The dialog says: " + string.Join(" / ", text) + ".";
        if (buttons.Count > 0) hint += " Its buttons: " + string.Join(", ", buttons) + ".";
        return hint;
    }

    private static string Name(string title) => string.IsNullOrWhiteSpace(title) ? "untitled" : "\"" + title.Trim() + "\"";

    /// <summary>
    /// A button or label as a person reads it: the access-key ampersand removed and the text cut
    /// to a length that fits an error message. Empty when there is nothing worth reporting.
    /// </summary>
    public static string Label(string? raw, int max = 160)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = raw.Replace("&&", "\u0001").Replace("&", "").Replace('\u0001', '&');
        text = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= max ? text : text[..max] + "...";
    }
}
