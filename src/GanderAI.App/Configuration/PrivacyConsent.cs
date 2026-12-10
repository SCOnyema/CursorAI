namespace GanderAI.App.Configuration;

/// <summary>
/// Tracks whether the user has been told, and has agreed, that their screen leaves the machine.
/// </summary>
/// <remarks>
/// Gander AI's trust boundary has always been real in the architecture and described in its
/// documentation, but neither of those reaches someone who double-clicks an executable. Before
/// another person's screen is sent to a third party, they have to be shown what is sent, when
/// it is sent, and to whom, and be able to decline.
///
/// Declining is a supported state rather than an exit: local-only capture still works, so the
/// application remains useful without agreeing to anything leaving the machine.
///
/// The version exists so that a later change to what is sent requires fresh agreement rather
/// than silently inheriting the old one.
/// </remarks>
public static class PrivacyConsent
{
    /// <summary>
    /// Current disclosure version. Increment when what leaves the machine changes, which
    /// invalidates previously stored agreement and asks again.
    /// </summary>
    /// <remarks>
    /// 2 added conversation history to what is sent. 3 added Anthropic as a possible
    /// recipient, whose API has no per-request retention flag. 4 added walkthroughs, which
    /// send a screenshot after each click on a highlight rather than only on a shortcut. 5 added
    /// tasks Gander AI does itself, which send one after each action the user approves.
    /// </remarks>
    public const int CurrentVersion = 5;

    public static bool IsAccepted(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.ConsentVersion == CurrentVersion;
    }

    /// <summary>
    /// What is sent, when, and to whom. Kept here rather than in the window so it can be
    /// asserted in tests and reused wherever the user needs reminding.
    /// </summary>
    public static string DisclosureText =>
        "Gander AI answers questions about your screen by sending a screenshot to a third-party "
        + "AI provider."
        + Environment.NewLine + Environment.NewLine
        + "What is sent, and only when you press Ask, Describe, or submit a typed question:"
        + Environment.NewLine
        + "  - a screenshot of the monitor your cursor is on"
        + Environment.NewLine
        + "  - your cursor position and the monitor's dimensions"
        + Environment.NewLine
        + "  - the name and window title of the application in front"
        + Environment.NewLine
        + "  - your question, as text"
        + Environment.NewLine
        + "  - your last few questions and Gander AI's answers from the past ten minutes, "
        + "so follow-up questions make sense (kept in memory only, never saved to disk)"
        + Environment.NewLine + Environment.NewLine
        + "When you ask Gander AI to walk you through a task (\"show me how to...\") or to do one "
        + "for you (\"open settings for me\"), it sends a new screenshot after each step: when "
        + "you click a highlighted control, approve an action, or press Describe. This continues "
        + "until the task is done, you stop it, or 12 steps have been sent. Gander AI clicks, "
        + "presses keys, types or scrolls only after you approve each action, and never types into "
        + "password or payment fields."
        + Environment.NewLine + Environment.NewLine
        + "That screenshot may contain anything visible at the time, including messages, "
        + "documents, credentials and other people's information."
        + Environment.NewLine + Environment.NewLine
        + "What is never sent:"
        + Environment.NewLine
        + "  - audio; speech is recognised and spoken entirely on this machine"
        + Environment.NewLine
        + "  - anything at all unless you press a shortcut or are in a walkthrough or task you "
        + "asked for; there is no background or periodic capture, and no screen recording"
        + Environment.NewLine + Environment.NewLine
        + "It goes only to the provider you choose in settings: Google Gemini, OpenAI, "
        + "Anthropic Claude, or an endpoint you configure yourself. If you also list backup "
        + "providers, a backup receives it only when your chosen provider is unavailable, and "
        + "the answer says which provider replied."
        + Environment.NewLine + Environment.NewLine
        + "Gemini and OpenAI requests are marked as not-for-retention. Anthropic's API has no "
        + "such per-request setting, so Claude requests are kept under Anthropic's own API "
        + "data-retention terms. Either way this describes what Gander AI asks for, not a "
        + "guarantee about the provider's handling. Review your provider's data-use terms "
        + "before sending anything sensitive."
        + Environment.NewLine + Environment.NewLine
        + "If you decline, Gander AI keeps working for local-only screenshots and nothing is "
        + "sent anywhere.";
}
