namespace GanderAI.App.Vision;

/// <summary>
/// A "Show me" walkthrough in progress: what the user is trying to do, and the steps already
/// given. Sent with each step's request in place of conversation history, so the model works
/// out the next single step from the goal and the current screen.
/// </summary>
/// <param name="Goal">The user's request, as they said or typed it.</param>
/// <param name="CompletedSteps">Instructions already given, oldest first.</param>
/// <param name="Acting">
/// True when the user asked Gander AI to do the task, so each step may propose an action for
/// them to approve; false when Gander AI only shows the way.
/// </param>
/// <param name="UserMessages">
/// What the user typed while it was running, oldest first: answers to a question it asked,
/// or corrections. Null or empty when they have said nothing since the request.
/// </param>
public sealed record WalkthroughContext(
    string Goal,
    IReadOnlyList<string> CompletedSteps,
    bool Acting = false,
    IReadOnlyList<string>? UserMessages = null);

/// <summary>Where a walkthrough stands after one step's reply.</summary>
public enum GuidanceStatus
{
    /// <summary>The reply is one more step for the user to take.</summary>
    Step,

    /// <summary>The screen shows the goal has been reached.</summary>
    Done,

    /// <summary>The model cannot see how to continue.</summary>
    Stuck
}
