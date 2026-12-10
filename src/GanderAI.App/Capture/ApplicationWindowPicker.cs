namespace GanderAI.App.Capture;

/// <summary>One top-level window, as seen when looking for the application the user is in.</summary>
internal sealed record WindowCandidate(
    nint Handle,
    uint ProcessId,
    string ClassName,
    bool IsVisible,
    bool IsMinimized,
    bool IsCloaked,
    bool IsToolWindow,
    bool IsNoActivate,
    int Width,
    int Height);

/// <summary>
/// Decides which window a question is about when Gander AI's own window is in front.
/// </summary>
/// <remarks>
/// Typing a question focuses Gander AI's panel, and approving an action with its button does
/// too, so the foreground window at capture was Gander AI itself rather than the application
/// being asked about. That sent the model "Gander AI" as the application in front, snapped
/// highlights against the panel's controls instead of the application's, and made every click
/// a task proposed fail its safety check, since the target belonged to another process than
/// the "foreground" one. The application meant is the one directly beneath Gander AI's windows.
/// </remarks>
internal static class ApplicationWindowPicker
{
    /// <summary>The taskbar and desktop: always present, never what a question is about.</summary>
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Progman",
        "WorkerW",
    };

    /// <summary>
    /// The first window, in Z-order from the top, that the user could be working in.
    /// </summary>
    /// <param name="windowsInZOrder">Top-level windows below the foreground one, topmost first.</param>
    /// <param name="ownProcessId">Gander AI's process, whose windows are skipped.</param>
    /// <returns>The window's handle, or 0 when there is none.</returns>
    internal static nint Choose(IEnumerable<WindowCandidate> windowsInZOrder, uint ownProcessId)
    {
        foreach (WindowCandidate window in windowsInZOrder)
        {
            if (window.ProcessId != ownProcessId
                && window.ProcessId != 0
                && window.IsVisible
                && !window.IsMinimized
                && !window.IsCloaked
                && !window.IsToolWindow
                && !window.IsNoActivate
                && window.Width > 0
                && window.Height > 0
                && !ShellClasses.Contains(window.ClassName))
            {
                return window.Handle;
            }
        }

        return 0;
    }
}
