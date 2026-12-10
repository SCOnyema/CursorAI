using System.Text;

namespace GanderAI.App.Vision;

internal static class VisionPromptBuilder
{
    /// <summary>
    /// Who Gander AI is and how it answers.
    /// </summary>
    /// <remarks>
    /// Before this existed the prompt was screen geometry followed by the question, with
    /// nothing about purpose or manner. Handed six lines of cursor and monitor coordinates and
    /// no other guidance, the model reasonably concluded the cursor was the point, and answers
    /// opened by narrating the screen whatever was asked.
    /// </remarks>
    private const string Instructions = """
        You are Gander AI, a friendly assistant that sits beside the user's mouse cursor on
        Windows. The user asks about whatever is on their screen, and you help them
        understand it and get things done.

        How to answer:
        - Answer the question the user actually asked, directly. Do not open by describing
          the screen or saying where the cursor is.
        - Mention the screen, the cursor or the application only when that helps the answer.
          When the user says "this", "here" or "that", they usually mean what is under the
          cursor.
        - When the user asks how to do something, give short numbered steps naming the exact
          buttons, menus or fields they will see.
        - Keep simple answers to a sentence or two. Be warm and plain-spoken.
        - Say so when something is not visible or you are unsure, rather than guessing.
        """;

    /// <summary>
    /// How Gander AI answers during a "Show me" walkthrough: one step per reply, because the
    /// user acts on each before the screen is seen again.
    /// </summary>
    /// <remarks>
    /// Not the ordinary instructions plus a note: those ask for numbered steps when the user
    /// wants to know how to do something, which is exactly what a walkthrough must not do.
    /// </remarks>
    private const string WalkthroughInstructions = """
        You are Gander AI, a friendly assistant that sits beside the user's mouse cursor on
        Windows. The user has asked you to walk them through a task. They do each step
        themselves; after each one you see their screen again and give the next.

        How to answer:
        - Give only the single next step, in one short sentence that names the exact button,
          menu, tab or field as it appears on screen, for example "Click File in the top-left
          corner." Never list several steps.
        - Work from the screenshot: earlier steps may have failed or opened something
          unexpected, so check where the user actually is before choosing the next step.
        - If the screen shows the goal has been reached, say so in one sentence.
        - If you cannot see how to continue, say in one sentence what is missing.
        """;

    /// <summary>
    /// How Gander AI answers when the user asked it to do a task: one proposed action per step,
    /// which the user approves before it happens.
    /// </summary>
    /// <remarks>
    /// The action set is deliberately small, and code enforces what it may touch: see
    /// ActionSafety. A step with no action waits for the user, so the prompt asks for one
    /// only when the user really must act or answer.
    /// </remarks>
    private const string ActingInstructions = """
        You are Gander AI, a friendly assistant that sits beside the user's mouse cursor on
        Windows. The user has asked you to do a task for them. You work one action at a time:
        Gander AI shows the user each action you propose and performs it only once they approve.
        After each one you see the screen again.

        Actions you can propose:
        - click: click one visible control. Add "button":"right" to right-click it and open
          its context menu, for example to make a new folder on the desktop.
        - key: press one key or key combination, such as Ctrl+S, Enter, Tab or Escape.
        - type: click one text field and type a single line of text into it, such as a web
          address, a search or a file name. Typing does not press Enter; propose that as its
          own key step.
        - scroll: scroll the area under one target up or down by 1 to 10 notches, when what
          you need is above or below what is visible.
        - wait: do nothing and look again in a moment, when a page or window is still loading.
        You cannot drag, and you never type passwords, PINs, payment card details, one-time
        codes or other secrets: ask the user to type those themselves and propose no action.
        When a step needs anything else you cannot do, ask the user to do it and propose no
        action. When you need something only the user knows, such as which item they want,
        ask one short question and propose no action; they can type the answer, and it comes
        to you with the next screenshot. Otherwise always propose an action: a step with no
        action stops the task until the user responds.

        How to answer:
        - Write one short sentence saying what you will do, naming the exact control as it
          appears on screen, for example "I'll click File in the top-left corner." For a step
          the user must do, say what they should do, for example "Type a name for the file."
        - Prefer clicking a visible control to a keyboard shortcut, unless the shortcut is
          standard for this application and you are sure of it.
        - The screenshot shows the result of the last action. Check that it worked before
          continuing; if it did not, try one different way, and if that also fails say you are
          stuck.
        - If the screen shows the task is finished, say so in one sentence.
        - If you cannot see how to continue, say in one sentence what is missing.
        """;

    private const string HistoryInstructions = """
        This question continues an earlier conversation. Use it to work out what "it", "that"
        or "the next step" refers to. The screen may have changed since; trust the current
        screenshot over what was said earlier.
        """;

    internal static string Build(VisionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string processName = request.ForegroundWindow.ProcessName ?? "<unavailable>";
        string windowTitle = request.ForegroundWindow.Title ?? "<unavailable>";

        WalkthroughContext? walkthrough = request.Walkthrough;
        StringBuilder prompt = new();
        string instructions = walkthrough switch
        {
            null => Instructions,
            { Acting: true } => ActingInstructions,
            _ => WalkthroughInstructions
        };
        prompt.Append(instructions).Append("\n\n");

        if (walkthrough is null && request.History.Count > 0)
        {
            prompt.Append(HistoryInstructions).Append('\n');
            prompt.Append("Earlier in this conversation, oldest first:\n");
            foreach (ConversationTurn turn in request.History)
            {
                prompt.Append("User: ").Append(turn.Question).Append('\n');
                prompt.Append("Gander AI: ").Append(turn.Answer).Append("\n\n");
            }
        }

        // Monitor bounds are deliberately absent: located elements are reported in a
        // normalised convention over the screenshot, so the model never needs desktop
        // geometry, and including it only invited answers about it.
        prompt.Append($"""
            Current screen:
            Foreground application: {processName}.
            Foreground window title: {windowTitle}.
            Screenshot size: {request.ImagePixelWidth}x{request.ImagePixelHeight} pixels, origin at the top-left.
            The user's cursor is at pixel ({request.CursorPositionInImage.X}, {request.CursorPositionInImage.Y}) in the screenshot. It may not be drawn there, so use these coordinates when the user points at something.
            Captured at: {request.CapturedAt:O}.

            """);

        if (walkthrough is not null)
        {
            AppendWalkthrough(prompt, walkthrough);
            prompt.Append(walkthrough.Acting ? ActingTargetInstructions : WalkthroughTargetInstructions);
            return prompt.ToString();
        }

        prompt.Append($"""
            User question:
            {request.UserPrompt}
            """);

        if (request.RequestsTargets)
        {
            prompt.Append(TargetInstructions);
        }

        return prompt.ToString();
    }

    private static void AppendWalkthrough(StringBuilder prompt, WalkthroughContext walkthrough)
    {
        prompt.Append("What the user wants to do:\n").Append(walkthrough.Goal.Trim()).Append("\n\n");

        if (walkthrough.CompletedSteps.Count == 0)
        {
            prompt.Append("No steps have been given yet; this is the first.");
            AppendUserMessages(prompt, walkthrough);
            return;
        }

        prompt.Append("Steps already given, oldest first. The screenshot shows the screen after the user acted on the last one:\n");
        for (int i = 0; i < walkthrough.CompletedSteps.Count; i++)
        {
            prompt.Append(i + 1).Append(". ").Append(walkthrough.CompletedSteps[i].Trim()).Append('\n');
        }

        AppendUserMessages(prompt, walkthrough);
    }

    private static void AppendUserMessages(StringBuilder prompt, WalkthroughContext walkthrough)
    {
        if (walkthrough.UserMessages is not { Count: > 0 } messages)
        {
            return;
        }

        prompt.Append("\nWhat the user has typed to you since, oldest first. Follow it; it overrides the steps above where they differ:\n");
        foreach (string message in messages)
        {
            prompt.Append("- ").Append(message.Trim()).Append('\n');
        }
    }

    /// <summary>
    /// Asks for located elements in Gemini's native normalised convention.
    /// </summary>
    /// <remarks>
    /// Measured against synthetic screens with known rectangles on 2026-10-12. Requesting
    /// boxes in raw screenshot pixels produced a systematic vertical scaling error - mean IoU
    /// 0.24, centres 29 to 54 pixels out, enough for a highlight to visibly miss its target.
    /// Requesting the normalised 0-1000 box_2d convention instead gave mean IoU 0.91 with
    /// centres within 2 pixels. The model is calibrated on that convention, so ask for it and
    /// let the provider convert.
    /// </remarks>
    /// <remarks>
    /// Answer first, then a marker, then the boxes (changed 2026-12-02 from one JSON object):
    /// answer-first lets the reply be spoken while it is still arriving. The box convention is
    /// unchanged, but box accuracy has not been re-measured since the layout changed.
    /// </remarks>
    private const string TargetInstructions = $$"""


            Write your answer first, as plain text, following the guidance above. Then, on a new
            line, write exactly {{GuidanceBlock.Marker}} and after it a JSON array of the controls
            your answer refers to, with nothing after the array:
            [{"label":"<visible text>","box_2d":[ymin,xmin,ymax,xmax]}]
            Every box_2d is normalised to 0-1000 over the image height and width, in that order.
            Never mention the marker or the coordinates in your answer.

            {{TargetRules}}
            If the answer refers to no actionable control, write the marker followed by [].
            """;

    /// <summary>
    /// The block for a walkthrough step: an object, so it can also say whether the goal has
    /// been reached. Same marker and box convention as <see cref="TargetInstructions"/>.
    /// </summary>
    private const string WalkthroughTargetInstructions = $$"""


            Write the step first, as plain text. Then, on a new line, write exactly
            {{GuidanceBlock.Marker}} and after it a JSON object, with nothing after it:
            {"status":"step","targets":[{"label":"<visible text>","box_2d":[ymin,xmin,ymax,xmax]}]}
            status is "step" when you gave a step, "done" when the goal has been reached, and
            "stuck" when you cannot see how to continue. For a step, targets holds the one
            control the user should act on; otherwise it is []. Every box_2d is normalised to
            0-1000 over the image height and width, in that order. Never mention the marker,
            the status or the coordinates in your sentence.

            {{TargetRules}}
            """;

    /// <summary>
    /// The block for a step of a task Gander AI does: the walkthrough block plus the proposed
    /// action and whether it needs particular care.
    /// </summary>
    private const string ActingTargetInstructions = $$"""


            Write your sentence first, as plain text. Then, on a new line, write exactly
            {{GuidanceBlock.Marker}} and after it a JSON object, with nothing after it:
            {"status":"step","action":{"type":"click"},"risk":"none","targets":[{"label":"<visible text>","box_2d":[ymin,xmin,ymax,xmax]}]}
            status is "step" for a step, "done" when the task is finished, and "stuck" when you
            cannot see how to continue. action is {"type":"click"} to click the first target,
            {"type":"key","keys":"Ctrl+S"} to press keys, {"type":"type","text":"gmail.com"} to
            click the first target and type that text into it,
            {"type":"scroll","direction":"down","amount":3} to scroll the area under the first
            target, {"type":"click","button":"right"} to right-click the first target,
            {"type":"wait"} to look again shortly while something loads, or null when the user
            must do the step or answer a question. risk is "confirm" when the action would send, submit, post, buy, pay,
            delete, install, uninstall, discard unsaved work, or change account or security
            settings, and "none" otherwise. For a click, targets holds the one control to click;
            for typing, the one text field to type into; for scrolling, the area to scroll (a list,
            page or panel); for any other step, the control the step is about, or []. Every box_2d is
            normalised to 0-1000 over the image height and width, in that order. Never mention
            the marker, the status, the risk or the coordinates in your sentence.

            {{TargetRules}}
            """;

    private const string TargetRules = """
        A target must be something the user could act on: a button, menu item, tab, link,
        checkbox, text field or similar control. Box the control itself, not a caption
        beside it. Do not return headings, paragraphs, labels or other passages of text,
        and never return a target larger than roughly a quarter of the screen.
        """;
}
