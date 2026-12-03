namespace CursorAI.App.Walkthroughs;

/// <summary>What a recognised request asks CursorAI to do.</summary>
internal enum WalkthroughKind
{
    /// <summary>Show the way; the user does every step.</summary>
    Guide,

    /// <summary>Do the task, proposing each action for the user to approve.</summary>
    Act
}

/// <summary>
/// Recognises a request to be walked through a task, or to have it done, as opposed to an
/// ordinary question.
/// </summary>
/// <remarks>
/// A phrase rather than a separate shortcut, so the same spoken or typed question box starts
/// either. Deliberately narrow: "show me what this does" is a question, not a task, and
/// starting a walkthrough for it would cost the user a step-by-step session they never asked
/// for. "For me" alone is not enough to act either: "what does this mean for me" is a
/// question, so acting also needs the request to open with something to do.
/// </remarks>
internal static class WalkthroughIntent
{
    private static readonly string[] GuideOpeners =
    [
        "show me how",
        "walk me through",
        "guide me",
        "take me through",
        "step me through",
    ];

    private static readonly string[] ActOpeners =
    [
        "do it for me",
        "do this for me",
        "do that for me",
    ];

    /// <summary>Verbs that can open a "... for me" request to act.</summary>
    private static readonly string[] ActVerbs =
    [
        "open", "close", "click", "create", "make", "start", "export", "save", "turn", "switch",
        "change", "go to", "find", "enable", "disable", "set", "add", "show", "hide", "launch",
        "run", "select", "press", "navigate", "toggle", "pin", "unpin", "maximize", "minimize",
    ];

    private static readonly string[] Politeness =
    [
        "please ",
        "can you ",
        "could you ",
        "would you ",
        "will you ",
        "hey cursor ",
        "ok ",
        "okay ",
    ];

    internal static bool IsWalkthroughRequest(string? question) => Classify(question) is not null;

    /// <summary>Guide, act, or null for an ordinary question.</summary>
    internal static WalkthroughKind? Classify(string? question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return null;
        }

        string text = Normalise(question);

        if (GuideOpeners.Any(opener => text.StartsWith(opener, StringComparison.Ordinal)))
        {
            return WalkthroughKind.Guide;
        }

        if (ActOpeners.Any(opener => text.StartsWith(opener, StringComparison.Ordinal)))
        {
            return WalkthroughKind.Act;
        }

        bool endsForMe = text.EndsWith(" for me", StringComparison.Ordinal);
        bool opensWithVerb = ActVerbs.Any(verb => text.StartsWith(verb + " ", StringComparison.Ordinal));
        return endsForMe && opensWithVerb ? WalkthroughKind.Act : null;
    }

    private static string Normalise(string question)
    {
        string text = question.Trim().ToLowerInvariant().Replace(",", string.Empty).TrimEnd('.', '?', '!', ' ');

        // Strip any number of polite openers, in any order: "okay can you please show me how".
        bool stripped;
        do
        {
            stripped = false;
            foreach (string lead in Politeness)
            {
                if (text.StartsWith(lead, StringComparison.Ordinal))
                {
                    text = text[lead.Length..].TrimStart();
                    stripped = true;
                }
            }
        }
        while (stripped);

        return text;
    }
}
