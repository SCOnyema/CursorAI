using System.Text.RegularExpressions;
using GanderAI.App.Vision;

namespace GanderAI.App.Walkthroughs;

/// <summary>Code's verdict on a proposed action, before the user is asked to approve it.</summary>
/// <param name="Allowed">False when Gander AI will not perform it at all, whatever the user says.</param>
/// <param name="Risky">True when the approval should carry a warning.</param>
/// <param name="Reason">Why it is refused or risky; null when neither.</param>
/// <param name="Keys">The parsed keys, for a key action that is allowed.</param>
internal sealed record ActionAssessment(bool Allowed, bool Risky, string? Reason, KeyChord? Keys = null);

/// <summary>
/// Decides what Gander AI may do on the user's behalf. The model proposes; this decides.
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

    /// <summary>Fields Gander AI never types into, whoever asks: it must not handle secrets.</summary>
    [GeneratedRegex(
        @"\b(password|passcode|passphrase|pin|cvv|cvc|security code|card number|credit card|"
        + @"debit card|expiry|expiration|social security|ssn|one-time|otp|verification code|"
        + @"2fa|two-factor|authenticator|secret|private key|recovery code|seed phrase)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretFields();

    /// <summary>Longest text Gander AI will type in one action.</summary>
    internal const int MaximumTypedLength = 500;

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
            case ActionKind.Click or ActionKind.RightClick:
                if (targets.Count == 0)
                {
                    return new(false, false, "there is no highlighted control to click");
                }

                return Verdict(action, wordReason, null);

            case ActionKind.Key:
                if (KeyChord.TryParse(action.Keys) is not { } keys)
                {
                    return new(false, false, $"\"{action.Keys}\" is not a key combination Gander AI knows");
                }

                // The Windows key reaches the shell rather than the application in front: Run
                // dialogs, the power menu, virtual desktops. None of that belongs in a task
                // approved one step at a time inside an application.
                if (keys.HasModifier(KeyChord.Windows))
                {
                    return new(false, false, "shortcuts using the Windows key act on Windows itself, not this application");
                }

                return Verdict(action, wordReason ?? KeyReason(keys), keys);

            case ActionKind.Type:
                return AssessTyping(action, about, wordReason, targets);

            // Scrolling changes nothing but the view, so it carries no warning of its own.
            case ActionKind.Scroll:
                if (targets.Count == 0)
                {
                    return new(false, false, "there is no highlighted area to scroll");
                }

                return action.ScrollNotches == 0
                    ? new(false, false, "it does not say which way to scroll")
                    : new(true, false, null);

            // Waiting does nothing at all.
            case ActionKind.Wait:
                return new(true, false, null);

            default:
                return new(false, false, "Gander AI does not know how to do that");
        }
    }

    private static ActionAssessment AssessTyping(
        ProposedAction action,
        string about,
        string? wordReason,
        IReadOnlyList<VisionTarget> targets)
    {
        string text = action.Text ?? string.Empty;

        if (targets.Count == 0)
        {
            return new(false, false, "there is no highlighted field to type into");
        }

        if (text.Length == 0)
        {
            return new(false, false, "there is nothing to type");
        }

        if (text.Length > MaximumTypedLength)
        {
            return new(false, false, $"it is longer than the {MaximumTypedLength} characters Gander AI types at once");
        }

        // A line break sends the message in most chat boxes and submits single-line forms, so
        // typing never includes one; Enter is its own approved key step.
        if (text.Any(char.IsControl))
        {
            return new(false, false, "it contains a line break or other control character; Gander AI types one line at a time");
        }

        if (SecretFields().Match(about) is { Success: true })
        {
            return new(false, false, "Gander AI never types into password, payment or verification-code fields");
        }

        return Verdict(action, wordReason, null);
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
        const ushort Enter = 0x0D;

        if (keys.Key == Delete)
        {
            return "it deletes";
        }

        // Enter submits forms and sends chat messages. It is also how an address is opened, so
        // it is allowed, but always asked about: "Approve all" never presses it unseen.
        if (keys.Key == Enter && !keys.HasModifier(KeyChord.Alt))
        {
            return "Enter may submit a form or send a message";
        }

        if ((keys.Key == F4 && keys.HasModifier(KeyChord.Alt))
            || (keys.Key is W or Q && keys.HasModifier(KeyChord.Control)))
        {
            return "it closes a window, which can lose unsaved work";
        }

        return null;
    }
}
