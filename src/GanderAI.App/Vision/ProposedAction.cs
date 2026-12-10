namespace GanderAI.App.Vision;

/// <summary>What kind of input Gander AI can perform on the user's behalf.</summary>
public enum ActionKind
{
    /// <summary>A primary-button click on the step's first target.</summary>
    Click,

    /// <summary>One key, or one key with modifiers, such as Ctrl+S.</summary>
    Key,

    /// <summary>One line of text typed into the step's first target, after clicking it.</summary>
    Type,

    /// <summary>The mouse wheel, over the step's first target.</summary>
    Scroll,

    /// <summary>A secondary-button click on the step's first target, to open a context menu.</summary>
    RightClick,

    /// <summary>Nothing to do yet: look again shortly, because something is still loading.</summary>
    Wait
}

/// <summary>
/// An action the model proposed for one step of a task the user asked Gander AI to do. It is
/// only a proposal: nothing is performed until the user approves it, and code decides
/// separately whether it is allowed at all.
/// </summary>
/// <param name="Kind">What to do.</param>
/// <param name="Keys">For <see cref="ActionKind.Key"/>, the keys as written, e.g. "Ctrl+Shift+N".</param>
/// <param name="Text">For <see cref="ActionKind.Type"/>, the text to type, exactly as proposed.</param>
/// <param name="ScrollNotches">
/// For <see cref="ActionKind.Scroll"/>, wheel notches: positive scrolls down, negative up.
/// </param>
/// <param name="FlaggedRisky">
/// The model marked it as one to confirm with care: sending, paying, deleting and the like.
/// Code applies its own checks too; this can only add a warning, never remove one.
/// </param>
public sealed record ProposedAction(
    ActionKind Kind,
    string? Keys = null,
    bool FlaggedRisky = false,
    string? Text = null,
    int ScrollNotches = 0);
