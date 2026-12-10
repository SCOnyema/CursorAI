using System.Windows;

namespace GanderAI.App.Ui;

/// <summary>
/// Keeps the response panel off the control a walkthrough is pointing at.
/// </summary>
/// <remarks>
/// The panel opens beside the cursor, and during a walkthrough the cursor sits on the control
/// just clicked, so the next control (a menu item dropping open under it, say) is often exactly
/// where the panel lands. The panel is excluded from screen capture, so the model cannot see
/// that it is in the way; a click aimed at the highlight would land on the panel instead.
/// </remarks>
internal static class PanelPlacement
{
    /// <summary>Gap kept from the work area's edges, in the same units as the inputs.</summary>
    internal const double EdgeInset = 12;

    /// <summary>
    /// Returns where to move the panel, or null when it already covers no target or no corner
    /// of the work area would be clear either. All rectangles share one coordinate space.
    /// </summary>
    internal static Rect? AwayFrom(Rect panel, Rect workArea, IReadOnlyList<Rect> targets)
    {
        if (targets.Count == 0 || !Overlaps(panel, targets))
        {
            return null;
        }

        double left = workArea.Left + EdgeInset;
        double right = workArea.Right - EdgeInset - panel.Width;
        double top = workArea.Top + EdgeInset;
        double bottom = workArea.Bottom - EdgeInset - panel.Height;

        // Bottom corners first: they are furthest from menus and toolbars, where most
        // walkthrough targets are.
        Point[] corners =
        [
            new(right, bottom),
            new(left, bottom),
            new(right, top),
            new(left, top),
        ];

        foreach (Point corner in corners)
        {
            Rect candidate = new(corner, panel.Size);
            if (!Overlaps(candidate, targets))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool Overlaps(Rect rect, IReadOnlyList<Rect> targets) =>
        targets.Any(target => rect.IntersectsWith(target));
}
