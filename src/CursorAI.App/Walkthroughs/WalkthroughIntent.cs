namespace CursorAI.App.Walkthroughs;

/// <summary>
/// Recognises a request to be walked through a task, as opposed to an ordinary question.
/// </summary>
/// <remarks>
/// A phrase rather than a separate shortcut, so the same spoken or typed question box starts
/// either. Deliberately narrow: "show me what this does" is a question, not a task, and
/// starting a walkthrough for it would cost the user a step-by-step session they never asked
/// for. Only phrasings that ask to be led through doing something qualify.
/// </remarks>
internal static class WalkthroughIntent
{
    private static readonly string[] Openers =
    [
        "show me how",
        "walk me through",
        "guide me",
        "take me through",
        "step me through",
    ];

    private static readonly string[] Politeness =
    [
        "please ",
        "can you ",
        "could you ",
        "would you ",
        "hey cursor ",
        "ok ",
        "okay ",
    ];

    internal static bool IsWalkthroughRequest(string? question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return false;
        }

        string text = question.Trim().ToLowerInvariant().Replace(",", string.Empty);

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

        return Openers.Any(opener => text.StartsWith(opener, StringComparison.Ordinal));
    }
}
