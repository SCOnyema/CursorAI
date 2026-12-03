using CursorAI.App.Capture;

namespace CursorAI.App.Walkthroughs;

/// <summary>
/// Decides, from polled samples of the primary mouse button and the cursor, when the user has
/// clicked one of the highlighted controls.
/// </summary>
/// <remarks>
/// Polling rather than a global mouse hook: the buddy already samples the cursor every 16 ms,
/// a click lasts far longer than that, and a polled button state cannot slow down or swallow
/// input system-wide the way a misbehaving low-level hook can.
///
/// A click counts when the button went down inside a target and has since come back up, so
/// the application receives the whole click before the screen is looked at again. Where the
/// release happens does not matter: a press on a menu that opens under the cursor is still the
/// click that was asked for.
/// </remarks>
internal sealed class ClickDetector
{
    /// <summary>Slack around each target, in physical pixels, for boxes that are slightly off.</summary>
    internal const int DefaultMargin = 8;

    private readonly IReadOnlyList<PhysicalScreenBounds> _targets;
    private readonly int _margin;
    private bool? _wasDown;
    private bool _pressedOnTarget;

    /// <param name="targets">Highlighted controls, in physical screen coordinates.</param>
    internal ClickDetector(IReadOnlyList<PhysicalScreenBounds> targets, int margin = DefaultMargin)
    {
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _margin = margin;
    }

    /// <summary>
    /// Feeds one sample. Returns true once, when a click that began on a target is released.
    /// </summary>
    internal bool Observe(bool buttonDown, PhysicalScreenPoint cursor)
    {
        // The first sample only establishes the state: a button already held when watching
        // began belongs to whatever happened before, not to this step.
        if (_wasDown is not { } wasDown)
        {
            _wasDown = buttonDown;
            return false;
        }

        _wasDown = buttonDown;

        if (buttonDown && !wasDown)
        {
            _pressedOnTarget = IsOnTarget(cursor);
            return false;
        }

        if (!buttonDown && wasDown && _pressedOnTarget)
        {
            _pressedOnTarget = false;
            return true;
        }

        return false;
    }

    internal bool IsOnTarget(PhysicalScreenPoint point) =>
        _targets.Any(t =>
            point.X >= (long)t.X - _margin
            && point.X <= (long)t.X + t.Width + _margin
            && point.Y >= (long)t.Y - _margin
            && point.Y <= (long)t.Y + t.Height + _margin);
}
