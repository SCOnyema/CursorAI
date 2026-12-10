using GanderAI.App.Vision;

namespace GanderAI.App.Walkthroughs;

/// <summary>One step as shown to the user.</summary>
/// <param name="Instruction">The sentence shown and spoken.</param>
/// <param name="Targets">The control to act on, in screenshot pixels; may be empty.</param>
/// <param name="Status">Step, done or stuck. A reply without a readable status counts as a step.</param>
/// <param name="Action">The action proposed for Gander AI to perform, when acting; otherwise null.</param>
internal sealed record WalkthroughStep(
    string Instruction,
    IReadOnlyList<VisionTarget> Targets,
    GuidanceStatus Status,
    ProposedAction? Action = null);

/// <summary>How a walkthrough ended, other than by cancellation or failure.</summary>
internal enum WalkthroughOutcome
{
    /// <summary>The model saw the goal reached.</summary>
    Completed,

    /// <summary>The model could not see how to continue.</summary>
    Stuck,

    /// <summary>The same step came back too many times in a row.</summary>
    Repeating,

    /// <summary>The step limit was reached first.</summary>
    StepLimit
}

/// <summary>What the walkthrough loop needs from the application.</summary>
internal interface IWalkthroughHost
{
    /// <summary>Captures the screen, asks for the next step, then shows and speaks it.</summary>
    Task<WalkthroughStep> RunStepAsync(WalkthroughContext context, CancellationToken cancellationToken);

    /// <summary>Completes once the user has acted on the step.</summary>
    Task WaitForUserAsync(WalkthroughStep step, CancellationToken cancellationToken);
}

/// <summary>
/// The "Show me" loop: ask for one step, wait for the user to act on it, look again.
/// </summary>
/// <remarks>
/// The guardrails live here rather than in the prompt, because a prompt cannot be relied on to
/// stop. Every step sends a screenshot and is paid for, so a model that keeps answering "step"
/// must not be able to keep a walkthrough going indefinitely, and one that repeats itself
/// (usually because the click did not do what it expected) is stopped and says so rather than
/// asking the user to make the same click forever.
/// </remarks>
internal static class WalkthroughRunner
{
    internal const int DefaultMaximumSteps = 12;

    /// <summary>The same instruction this many times in a row ends the walkthrough.</summary>
    internal const int MaximumRepeats = 3;

    internal static async Task<WalkthroughOutcome> RunAsync(
        string goal,
        IWalkthroughHost host,
        CancellationToken cancellationToken,
        int maximumSteps = DefaultMaximumSteps,
        bool acting = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentNullException.ThrowIfNull(host);

        List<string> given = [];
        string? previous = null;
        int repeats = 0;

        for (int stepNumber = 1; stepNumber <= maximumSteps; stepNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WalkthroughStep step = await host.RunStepAsync(new WalkthroughContext(goal, [.. given], acting), cancellationToken);

            switch (step.Status)
            {
                case GuidanceStatus.Done:
                    return WalkthroughOutcome.Completed;
                case GuidanceStatus.Stuck:
                    return WalkthroughOutcome.Stuck;
            }

            string instruction = step.Instruction.Trim();

            // Scrolling a long page is the same step several times over, by design; the step
            // limit still bounds it.
            if (step.Action?.Kind == ActionKind.Scroll)
            {
                previous = null;
                repeats = 0;
            }
            else
            {
                repeats = string.Equals(instruction, previous, StringComparison.OrdinalIgnoreCase) ? repeats + 1 : 1;
                previous = instruction;
            }

            if (repeats >= MaximumRepeats)
            {
                return WalkthroughOutcome.Repeating;
            }

            given.Add(instruction);
            await host.WaitForUserAsync(step, cancellationToken);
        }

        return WalkthroughOutcome.StepLimit;
    }
}
