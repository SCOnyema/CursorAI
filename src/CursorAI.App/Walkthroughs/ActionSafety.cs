using System.Text.RegularExpressions;
using CursorAI.App.Vision;

namespace CursorAI.App.Walkthroughs;

/// <summary>Code's verdict on a proposed action, before the user is asked to approve it.</summary>
/// <param name="Allowed">False when CursorAI will not perform it at all, whatever the user says.</param>
/// <param name="Risky">True when the approval should carry a warning.</param>
/// <param name="Reason">Why it is refused or risky; null when neither.</param>
/// <param name="Keys">The parsed keys, for a key action that is allowed.</param>
internal sealed record ActionAssessment(bool Allowed, bool Risky, string? Reason, KeyChord? Keys = null);

/// <summary>
/// Decides what CursorAI may do on the user's behalf. The model proposes; this decides.
/// </summary>
/// <remarks>
/// Nothing here relies on the model's honesty: its own "risk" flag can add a warning but never
/// remove one, and the refusals hold whatever it says. Every allowed action is still approved
/// by the user first. The warning is for the actions where a mistaken approval costs the most,
/// so they are worth reading twice.
/// </remarks>
internal static partial class ActionSafety
{
    [GeneratedRegex(
        @"\b(send|sent|submit|post|publish|share|buy|purchase|order|pay|payment|checkout|transfer|"
        + @"delete|remove|erase|wipe|format|uninstall|install|discard|overwrite|reset|"
        + @"empty|sign out|log out|logout|unsubscribe|deactivate|password)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RiskyWords();

    internal static ActionAssessment Assess(
        ProposedAction action,
        string instruction,
        IReadOnlyList<VisionTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(action);

        string about = string.Join(' ', [instruction, .. targets.Select(t => t.Label)]);
        string? wordReason = RiskyWords().Match(about) is { Success: true } match
            ? $"it may {match.Value.ToLowerInvariant()} something"
            : null;

        switch (action.Kind)
        {
            case ActionKind.Click:
                if (targets.Count == 0)
                {
                    return new(false, false, "there is no highlighted control to click");
                }

                return Verdict(action, wordReason, null);

            case ActionKind.Key:
                if (KeyChord.TryParse(action.Keys) is not { } keys)
                {
                    return new(false, false, $"\"{action.Keys}\" is not a key combination CursorAI knows");
                }

                // The Windows key reaches the shell rather than the application in front: Run
                // dialogs, the power menu, virtual desktops. None of that belongs in a task
                // approved one step at a time inside an application.
                if (keys.HasModifier(KeyChord.Windows))
                {
                    return new(false, false, "shortcuts using the Windows key act on Windows itself, not this application");
                }

                return Verdict(action, wordReason ?? KeyReason(keys), keys);

            default:
                return new(false, false, "CursorAI does not know how to do that");
        }
    }

    private static ActionAssessment Verdict(ProposedAction action, string? reason, KeyChord? keys)
    {
        if (reason is not null)
        {
            return new(true, true, reason, keys);
        }

        return action.FlaggedRisky
            ? new(true, true, "it may have effects that are hard to undo", keys)
            : new(true, false, null, keys);
    }

    /// <summary>Keys that close windows or delete, which can lose work in one press.</summary>
    private static string? KeyReason(KeyChord keys)
    {
        const ushort F4 = 0x73;
        const ushort W = 'W';
        const ushort Q = 'Q';
        const ushort Delete = 0x2E;

        if (keys.Key == Delete)
        {
            return "it deletes";
        }

        if ((keys.Key == F4 && keys.HasModifier(KeyChord.Alt))
            || (keys.Key is W or Q && keys.HasModifier(KeyChord.Control)))
        {
            return "it closes a window, which can lose unsaved work";
        }

        return null;
    }
}
