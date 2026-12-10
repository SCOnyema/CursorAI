namespace GanderAI.App.Walkthroughs;

/// <summary>What a recognised request asks Gander AI to do.</summary>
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

    /// <summary>
    /// Verbs that make a request an instruction to act on the screen: "open adobe", "close the
    /// window", "can you open a new tab". Deliberately excludes verbs that usually ask for
    /// writing or explaining rather than doing ("make this shorter", "find the bug", "show me
    /// what this does"); those only act when they end in "for me".
    /// </summary>
    private static readonly string[] ActVerbs =
    [
        "open", "close", "click", "start", "export", "save", "turn on", "turn off", "switch",
        "go to", "enable", "disable", "launch", "run", "press", "navigate to", "toggle", "pin",
        "unpin", "maximize", "maximise", "minimize", "minimise", "quit", "exit", "mute", "unmute",
    ];

    /// <summary>Further verbs that act only with "for me", being more often about content.</summary>
    private static readonly string[] ForMeVerbs =
    [
        "create", "make", "change", "find", "set", "add", "show", "hide", "select", "turn", "new",
    ];

    /// <summary>Openers that make a question mark a request rather than a question.</summary>
    private static readonly string[] RequestOpeners = ["can you ", "could you ", "would you ", "will you ", "can u "];

    private static readonly string[] Politeness =
    [
        "please ",
        "can you ",
        "could you ",
        "would you ",
        "will you ",
        "can u ",
        "i want you to ",
        "i'd like you to ",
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

        // "Open source licences: which one is this?" opens with a verb but asks a question. A
        // question mark means a question, unless it is a polite request: "can you open settings?".
        string lowered = question.Trim().ToLowerInvariant();
        bool isQuestion = lowered.EndsWith('?')
            && !RequestOpeners.Any(opener => lowered.Replace("please ", string.Empty).StartsWith(opener, StringComparison.Ordinal));

        if (!isQuestion && ActVerbs.Any(verb => OpensWith(text, verb)))
        {
            return WalkthroughKind.Act;
        }

        // "Create a new folder on my desktop" makes a thing on screen, not text: something new
        // to create is an instruction even without "for me".
        if (!isQuestion && NewThingOpeners.Any(opener => text.StartsWith(opener, StringComparison.Ordinal)))
        {
            return WalkthroughKind.Act;
        }

        bool endsForMe = text.EndsWith(" for me", StringComparison.Ordinal);
        return endsForMe && ForMeVerbs.Any(verb => OpensWith(text, verb)) ? WalkthroughKind.Act : null;
    }

    private static readonly string[] NewThingOpeners =
    [
        "create a new ", "create new ", "make a new ", "make new ", "add a new ", "add new ",
    ];

    private static readonly string[] StopWords =
    [
        "stop", "cancel", "stop it", "stop the task", "cancel the task", "never mind", "nevermind", "abort",
    ];

    /// <summary>A typed "stop" or "cancel" while a task runs: the same as the Stop shortcut.</summary>
    internal static bool IsStopRequest(string? message) =>
        !string.IsNullOrWhiteSpace(message) && StopWords.Contains(Normalise(message), StringComparer.Ordinal);

    /// <summary>The verb followed by something to act on; a bare "open" is not a request.</summary>
    private static bool OpensWith(string text, string verb) =>
        text.StartsWith(verb + " ", StringComparison.Ordinal) && text.Length > verb.Length + 1;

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
