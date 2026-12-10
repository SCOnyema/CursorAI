using GanderAI.App.Capture;

namespace GanderAI.Tests;

public class ApplicationWindowPickerTests
{
    private const uint Own = 100;

    private static WindowCandidate Window(
        nint handle,
        uint process = 200,
        string className = "Chrome_WidgetWin_1",
        bool visible = true,
        bool minimized = false,
        bool cloaked = false,
        bool toolWindow = false,
        bool noActivate = false,
        int width = 1200,
        int height = 800) =>
        new(handle, process, className, visible, minimized, cloaked, toolWindow, noActivate, width, height);

    [Fact]
    public void SkipsGanderAIsOwnWindows_AndPicksTheApplicationBeneath()
    {
        // Typing a question focuses Gander AI's panel; the browser beneath is what was asked about.
        nint chosen = ApplicationWindowPicker.Choose(
            [Window(1, process: Own, className: "HwndWrapper"), Window(2, process: Own), Window(3)],
            Own);

        Assert.Equal(3, chosen);
    }

    [Fact]
    public void SkipsTheTaskbarAndDesktop()
    {
        nint chosen = ApplicationWindowPicker.Choose(
            [Window(1, className: "Shell_TrayWnd"), Window(2, className: "Progman"), Window(3, className: "Notepad")],
            Own);

        Assert.Equal(3, chosen);
    }

    [Fact]
    public void SkipsHiddenMinimisedCloakedToolAndZeroSizedWindows()
    {
        nint chosen = ApplicationWindowPicker.Choose(
            [
                Window(1, visible: false),
                Window(2, minimized: true),
                Window(3, cloaked: true),
                Window(4, toolWindow: true),
                Window(5, noActivate: true),
                Window(6, width: 0),
                Window(7),
            ],
            Own);

        Assert.Equal(7, chosen);
    }

    [Fact]
    public void ReturnsNothing_WhenNoWindowQualifies()
    {
        Assert.Equal(0, ApplicationWindowPicker.Choose([Window(1, process: Own), Window(2, visible: false)], Own));
    }
}
