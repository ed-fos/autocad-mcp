using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Nodal.AcadMcp.Contracts;

namespace Nodal.AcadMcp.Addin;

/// <summary>
/// A modal dialog found in front of AutoCAD, with what it shows. <see cref="Working"/> marks a
/// progress window: AutoCAD is busy behind it and it closes by itself.
/// </summary>
internal sealed record OpenDialog(nint Handle, string Title, string ClassName, IReadOnlyList<string> Text,
    IReadOnlyList<string> Buttons, bool Working);

/// <summary>What became of a dialog that was asked to cancel.</summary>
internal enum CancelOutcome
{
    /// <summary>It took the cancel and closed.</summary>
    Cancelled,
    /// <summary>It closed through its close box.</summary>
    Closed,
    /// <summary>Its Cancel button is disabled, so nothing was sent.</summary>
    CancelDisabled,
    /// <summary>It is still open.</summary>
    StillOpen,
}

/// <summary>
/// Sees and cancels the modal dialog that is keeping AutoCAD from running tools.
///
/// Everything here is plain Win32 on window handles, so it is safe from the bridge's listener
/// threads, which is the point: while a dialog is open the main thread never reaches the idle
/// loop that runs tools, and only a thread that is not waiting on it can say why. Which window
/// counts as the dialog is decided by <see cref="ModalDialogs"/>, where it is unit-tested.
/// </summary>
internal static class DialogWatch
{
    private const uint GwOwner = 4;
    private const uint WmClose = 0x0010;
    private const uint WmCommand = 0x0111;
    private const int IdCancel = 2;
    private const int MaxTexts = 12;
    private const int GwlStyle = -16;
    private const long WsSysMenu = 0x00080000;
    private const uint ScClose = 0xF060;
    private const uint MfGrayedOrDisabled = 0x0003;
    private const uint MenuItemMissing = 0xFFFFFFFF;
    private const long ObserveEveryMs = 1500;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint PbmGetRange = 0x0407;
    private const uint PbmGetPos = 0x0408;
    private const uint GaParent = 1;
    private const int GclStyle = -26;
    private const long CsNoClose = 0x0200;

    private static nint _mainWindow;

    // The windows that were on screen the last time the main window was seen enabled. A modal
    // dialog cannot be among them, so they are left out when looking for one. Null until the
    // first look. Replaced whole, never changed in place, so any thread may read it.
    private static volatile HashSet<long>? _modeless;
    private static long _observedAt = -ObserveEveryMs;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>
    /// Called once on the main thread at start-up, where reading AutoCAD's window is safe. Takes
    /// the first note of what is on screen, so a dialog already open at the first call is told
    /// apart from the palettes.
    /// </summary>
    internal static void Remember(nint mainWindow)
    {
        _mainWindow = mainWindow;
        Observe(force: true);
    }

    private static nint MainWindow
    {
        get
        {
            if (_mainWindow != 0 && IsWindow(_mainWindow)) return _mainWindow;
            try { _mainWindow = Process.GetCurrentProcess().MainWindowHandle; } catch { _mainWindow = 0; }
            return _mainWindow;
        }
    }

    /// <summary>
    /// Notes which windows are on screen while no dialog is open, so that a palette or the status
    /// window is not taken for a dialog later. Cheap. Called at the start of every tool call,
    /// where it looks at most once in a while, and with <paramref name="force"/> when a call ends,
    /// to catch what the call opened. Never throws.
    /// </summary>
    internal static void Observe(bool force = false)
    {
        try
        {
            var now = Clock.ElapsedMilliseconds;
            if (!force && now - Interlocked.Read(ref _observedAt) < ObserveEveryMs) return;

            var main = MainWindow;
            if (main == 0 || !IsWindowEnabled(main)) return;

            var pid = (uint)Environment.ProcessId;
            var seen = new HashSet<long>();
            EnumWindows((handle, _) =>
            {
                GetWindowThreadProcessId(handle, out var owner);
                if (owner == pid && IsWindowVisible(handle)) seen.Add(handle);
                return true;
            }, 0);
            // A modal dialog disables the main window before it shows itself. Still enabled now
            // means nothing seen was a modal dialog; disabled means one may have opened during the
            // look, so the note is not kept.
            if (!IsWindowEnabled(main)) return;
            Interlocked.Exchange(ref _observedAt, now);
            _modeless = seen;
        }
        catch
        {
            // Without the note, the search simply considers every window, as it would at start-up.
        }
    }

    /// <summary>The dialog blocking AutoCAD right now, or null. Never throws: a failed look is "no dialog".</summary>
    internal static OpenDialog? Blocking()
    {
        try
        {
            var main = MainWindow;
            if (main == 0 || IsWindowEnabled(main)) return null;

            var pid = (uint)Environment.ProcessId;
            var windows = new List<WindowInfo>();
            EnumWindows((handle, _) =>
            {
                GetWindowThreadProcessId(handle, out var owner);
                if (owner != pid) return true;
                // Only a visible, enabled window can be the dialog, so only those are asked for
                // their title: asking costs a message to the window's thread.
                var visible = IsWindowVisible(handle);
                var enabled = IsWindowEnabled(handle);
                windows.Add(new WindowInfo(handle, GetWindow(handle, GwOwner), visible, enabled,
                    visible && enabled ? TextOf(handle) : "", ClassOf(handle)));
                return true;
            }, 0);

            var found = ModalDialogs.FindBlocking(main, false, ActiveWindowOf(main), windows, _modeless);
            if (found is not { } dialog) return null;

            var (text, buttons, working) = Contents((nint)dialog.Handle);
            return new OpenDialog((nint)dialog.Handle, dialog.Title, dialog.ClassName, text, buttons, working);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Cancels the dialog the way Esc or its close box would, never by pressing one of its other
    /// buttons: a tool that could click OK, Yes or "Always Load" for the user would answer
    /// questions only the user should. It also sends nothing that Esc or the close box would not:
    /// a dialog whose Cancel button is disabled is left alone, and so is one that answered the
    /// cancel with a prompt of its own, since a second cancel would land underneath that prompt.
    /// </summary>
    internal static async Task<CancelOutcome> CancelAsync(OpenDialog dialog, int timeoutMs)
    {
        var half = Math.Max(250, timeoutMs / 2);

        if (dialog.ClassName == ModalDialogs.DialogClass)
        {
            var button = GetDlgItem(dialog.Handle, IdCancel);
            if (button != 0 && !IsWindowEnabled(button)) return CancelOutcome.CancelDisabled;

            // What a click on Cancel sends: the button's id, and the button itself when there is
            // one. Sent rather than posted, so this knows the dialog has dealt with it. One that
            // has not in time (its thread is busy, or the cancel raised a prompt of its own) is
            // left alone: a close now would land behind the cancel, or underneath that prompt.
            if (SendMessageTimeout(dialog.Handle, WmCommand, IdCancel, button, SmtoAbortIfHung, (uint)half, out _) == 0)
                return !IsWindow(dialog.Handle) || !IsWindowVisible(dialog.Handle) ? CancelOutcome.Cancelled : CancelOutcome.StillOpen;
            if (await GoneAsync(dialog.Handle, half).ConfigureAwait(false)) return CancelOutcome.Cancelled;
        }

        if (!IsWindow(dialog.Handle) || !IsWindowVisible(dialog.Handle)) return CancelOutcome.Cancelled;
        if (!IsWindowEnabled(dialog.Handle) || Blocking()?.Handle != dialog.Handle) return CancelOutcome.StillOpen;
        if (!CloseBoxWorks(dialog.Handle)) return CancelOutcome.StillOpen;

        PostMessage(dialog.Handle, WmClose, 0, 0);
        return await GoneAsync(dialog.Handle, half).ConfigureAwait(false) ? CancelOutcome.Closed : CancelOutcome.StillOpen;
    }

    /// <summary>
    /// False when the window has a system menu whose Close is greyed or removed, or its class
    /// turns closing off: the window is saying it cannot be closed now. A window with no system
    /// menu at all is sent the close and left to decide, as Alt+F4 would leave it.
    /// </summary>
    private static bool CloseBoxWorks(nint handle)
    {
        try
        {
            if ((GetClassLongPtr(handle, GclStyle) & CsNoClose) != 0) return false;
            if ((GetWindowLongPtr(handle, GwlStyle) & WsSysMenu) == 0) return true;
            var menu = GetSystemMenu(handle, false);
            if (menu == 0) return true;
            var state = GetMenuState(menu, ScClose, 0);
            return state != MenuItemMissing && (state & MfGrayedOrDisabled) == 0;
        }
        catch
        {
            return true;
        }
    }

    private static async Task<bool> GoneAsync(nint handle, int timeoutMs)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (!IsWindow(handle) || !IsWindowVisible(handle)) return true;
            await Task.Delay(50).ConfigureAwait(false);
        }
        return !IsWindow(handle) || !IsWindowVisible(handle);
    }

    /// <summary>
    /// The dialog's own words: its labels and its buttons, for a dialog built from Win32 controls,
    /// and whether it is a progress window.
    /// </summary>
    private static (List<string> Text, List<string> Buttons, bool Working) Contents(nint dialog)
    {
        var text = new List<string>();
        var buttons = new List<string>();
        var bars = new List<string>();
        EnumChildWindows(dialog, (child, _) =>
        {
            if (!IsWindowVisible(child)) return true;
            var kind = ClassOf(child);
            if (ModalDialogs.IsProgressBar(kind) && !InToolbar(child, dialog) && Moving(child)) bars.Add(kind);

            var label = ModalDialogs.Label(TextOf(child));
            if (label.Length == 0) return true;

            if (kind.Equals("Button", StringComparison.OrdinalIgnoreCase))
            {
                if (buttons.Count < MaxTexts && !buttons.Contains(label)) buttons.Add(label);
            }
            else if (kind.Equals("Static", StringComparison.OrdinalIgnoreCase))
            {
                if (text.Count < MaxTexts && !text.Contains(label)) text.Add(label);
            }
            return true;
        }, 0);
        return (text, buttons, ModalDialogs.IsWorking(bars));
    }

    /// <summary>
    /// Whether a control sits in a toolbar or an address bar rather than in the dialog's own
    /// layout. The address bar of a Windows file dialog is built on a progress bar that says
    /// nothing about work in progress.
    /// </summary>
    private static bool InToolbar(nint control, nint dialog)
    {
        var parent = GetAncestor(control, GaParent);
        for (var depth = 0; parent != 0 && parent != dialog && depth < 16; depth++)
        {
            var kind = ClassOf(parent);
            if (kind.Equals("ReBarWindow32", StringComparison.OrdinalIgnoreCase)
                || kind.Equals("Address Band Root", StringComparison.OrdinalIgnoreCase)) return true;
            parent = GetAncestor(parent, GaParent);
        }
        return false;
    }

    /// <summary>
    /// Whether a progress bar is short of its end. One at its end waits for its Close button. A
    /// bar that does not answer in 100 ms belongs to a thread that is busy, which is what work
    /// in progress looks like.
    /// </summary>
    private static bool Moving(nint bar)
    {
        if (SendMessageTimeout(bar, PbmGetRange, 0, 0, SmtoAbortIfHung, 100, out var high) == 0) return true;
        if (SendMessageTimeout(bar, PbmGetPos, 0, 0, SmtoAbortIfHung, 100, out var position) == 0) return true;
        return high <= 0 || position < high;
    }

    private static long ActiveWindowOf(nint main)
    {
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var thread = GetWindowThreadProcessId(main, out _);
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Active : 0;
    }

    private static string TextOf(nint handle)
    {
        var buffer = new StringBuilder(512);
        // SendMessageTimeout rather than GetWindowText: a window of a thread that is busy would
        // otherwise hold this thread until it answers.
        return SendMessageTimeout(handle, 0x000D, buffer.Capacity, buffer, 0x0002, 200, out _) != 0 ? buffer.ToString() : "";
    }

    private static string ClassOf(nint handle)
    {
        var buffer = new StringBuilder(256);
        return GetClassName(handle, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
    }

    private delegate bool EnumProc(nint handle, nint param);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public int Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, nint param);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumProc callback, nint param);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint handle, uint relation);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint dialog, int id);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint handle, int index);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern nint GetClassLongPtr(nint handle, int index);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint handle, uint flags);
    [DllImport("user32.dll")] private static extern nint GetSystemMenu(nint handle, bool revert);
    [DllImport("user32.dll")] private static extern uint GetMenuState(nint menu, uint item, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint handle);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint handle, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint handle, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint handle, uint message, nint wParam, StringBuilder lParam, uint flags, uint timeoutMs, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint handle, uint message, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);
}
