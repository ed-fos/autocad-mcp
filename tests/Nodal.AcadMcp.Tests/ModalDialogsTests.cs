using Nodal.AcadMcp.Contracts;
using Xunit;

namespace Nodal.AcadMcp.Tests;

/// <summary>
/// Which window, if any, is the modal dialog that keeps AutoCAD from running tools. A wrong
/// "yes" refuses a call that would have run; a wrong "no" leaves the call waiting for a person.
/// </summary>
public class ModalDialogsTests
{
    private const long Main = 100;

    private static WindowInfo Window(long handle, long owner = Main, bool visible = true, bool enabled = true,
        string title = "", string className = "AfxFrame") => new(handle, owner, visible, enabled, title, className);

    private static WindowInfo MainWindow(bool enabled) => new(Main, 0, true, enabled, "AutoCAD", "AfxMDIFrame");

    [Fact]
    public void An_enabled_main_window_means_no_dialog_whatever_else_is_open()
    {
        var windows = new[] { Window(1, title: "Properties"), Window(2, title: "Looks like a dialog", className: ModalDialogs.DialogClass), MainWindow(true) };

        Assert.Null(ModalDialogs.FindBlocking(Main, mainEnabled: true, activeWindow: 2, windows));
    }

    [Fact]
    public void The_active_window_of_a_disabled_main_window_is_the_dialog()
    {
        var windows = new[] { Window(1, title: "Tool Palettes"), Window(2, title: "Generate Section/Elevation", className: "HwndWrapper"), MainWindow(false) };

        var found = ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 2, windows);

        Assert.Equal(2, found?.Handle);
    }

    [Fact]
    public void A_dialog_opened_from_a_dialog_is_the_one_reported()
    {
        // The first dialog is disabled by the second, as the main window is by the first.
        var windows = new[]
        {
            Window(3, owner: 2, title: "Select Color", className: ModalDialogs.DialogClass),
            Window(2, enabled: false, title: "Layer Properties", className: ModalDialogs.DialogClass),
            MainWindow(false),
        };

        var found = ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 3, windows);

        Assert.Equal("Select Color", found?.Title);
    }

    [Fact]
    public void Without_an_active_window_a_standard_dialog_box_wins_over_a_palette()
    {
        var windows = new[] { Window(1, title: "Styles Browser"), Window(2, title: "Plot", className: ModalDialogs.DialogClass), MainWindow(false) };

        var found = ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 0, windows);

        Assert.Equal("Plot", found?.Title);
    }

    [Fact]
    public void A_standard_dialog_box_owned_through_another_window_still_counts()
    {
        var windows = new[] { Window(5, owner: 4, title: "Confirm", className: ModalDialogs.DialogClass), Window(4, enabled: false, title: "Options"), MainWindow(false) };

        var found = ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 0, windows);

        Assert.Equal("Confirm", found?.Title);
    }

    [Fact]
    public void Hidden_and_disabled_windows_are_never_the_dialog()
    {
        var windows = new[]
        {
            Window(1, visible: false, title: "Hidden", className: ModalDialogs.DialogClass),
            Window(2, enabled: false, title: "Disabled", className: ModalDialogs.DialogClass),
            MainWindow(false),
        };

        Assert.Null(ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 1, windows));
    }

    [Fact]
    public void A_window_the_main_window_does_not_own_is_reported_only_when_it_is_active()
    {
        var stray = Window(7, owner: 0, title: "Somebody else's window");
        var windows = new[] { stray, MainWindow(false) };

        Assert.Null(ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 0, windows));
        Assert.Equal(7, ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 7, windows)?.Handle);
    }

    [Fact]
    public void A_window_that_was_open_before_the_dialog_is_never_the_dialog()
    {
        // The person clicked a palette while the dialog was up, so the palette is the active window.
        var windows = new[]
        {
            Window(1, title: "Styles Browser", className: "HwndWrapper"),
            Window(2, title: "Plot", className: ModalDialogs.DialogClass),
            MainWindow(false),
        };
        var openBefore = new HashSet<long> { 1, Main };

        var found = ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 1, windows, openBefore);

        Assert.Equal("Plot", found?.Title);
    }

    [Fact]
    public void Only_windows_that_were_open_before_means_no_dialog_is_reported()
    {
        var windows = new[] { Window(1, title: "Styles Browser"), Window(2, title: "Tool Palettes"), MainWindow(false) };

        Assert.Null(ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 1, windows, new HashSet<long> { 1, 2 }));
    }

    [Fact]
    public void A_dialog_with_a_progress_bar_is_working_not_waiting()
    {
        Assert.True(ModalDialogs.IsWorking(new[] { "Static", "msctls_progress32", "Button" }));
        Assert.False(ModalDialogs.IsWorking(new[] { "Static", "Button", "Edit" }));
        Assert.False(ModalDialogs.IsWorking(Array.Empty<string>()));
    }

    [Fact]
    public void A_winforms_progress_bar_is_a_progress_bar()
    {
        // WinForms registers its own class name built on the Windows control's.
        Assert.True(ModalDialogs.IsProgressBar("WindowsForms10.msctls_progress32.app.0.141b42a_r6_ad1"));
        Assert.True(ModalDialogs.IsWorking(new[] { "WindowsForms10.msctls_progress32.app.0.2bf8098_r6_ad1" }));
        Assert.False(ModalDialogs.IsProgressBar("WindowsForms10.BUTTON.app.0.141b42a_r6_ad1"));
    }

    [Fact]
    public void Before_any_note_of_the_screen_a_palette_does_not_beat_a_dialog_box()
    {
        // No note was ever taken, so nothing rules the palette out; the person clicked it while
        // the dialog was up. An owned standard dialog box is the better answer.
        var windows = new[]
        {
            Window(1, title: "Styles Browser", className: "HwndWrapper"),
            Window(2, title: "Plot", className: ModalDialogs.DialogClass),
            MainWindow(false),
        };

        Assert.Equal("Plot", ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 1, windows, modeless: null)?.Title);
        // With a note that does not list the palette, it opened after the note: it is the newer
        // window and the active one, so it is taken for the dialog.
        Assert.Equal("Styles Browser", ModalDialogs.FindBlocking(Main, mainEnabled: false, activeWindow: 1, windows, new HashSet<long> { Main })?.Title);
    }

    [Fact]
    public void An_unknown_main_window_reports_nothing()
    {
        Assert.Null(ModalDialogs.FindBlocking(0, mainEnabled: false, activeWindow: 2, new[] { Window(2) }));
    }

    [Fact]
    public void The_message_says_nothing_ran_and_the_hint_carries_the_dialogs_own_words()
    {
        var message = ModalDialogs.Message("Generate Section/Elevation");
        var hint = ModalDialogs.Hint(["Select objects"], ["OK", "Cancel", "Help"]);

        Assert.Contains("\"Generate Section/Elevation\"", message);
        Assert.Contains("did nothing", message);
        Assert.Contains("dismiss_dialog", hint);
        Assert.Contains("Select objects", hint);
        Assert.Contains("OK, Cancel, Help", hint);
    }

    [Fact]
    public void A_dialog_without_a_title_is_still_described()
    {
        Assert.Contains("untitled", ModalDialogs.Message("  "));
        Assert.DoesNotContain("says", ModalDialogs.Hint([], []));
    }

    [Theory]
    [InlineData("&Cancel", "Cancel")]
    [InlineData("Load &Once", "Load Once")]
    [InlineData("Save && Close", "Save & Close")]
    [InlineData("  two\r\n  lines ", "two lines")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void A_label_reads_as_a_person_sees_it(string? raw, string expected)
    {
        Assert.Equal(expected, ModalDialogs.Label(raw));
    }

    [Fact]
    public void A_long_label_is_cut()
    {
        var label = ModalDialogs.Label(new string('x', 500), max: 20);

        Assert.Equal(23, label.Length);
        Assert.EndsWith("...", label);
    }
}
