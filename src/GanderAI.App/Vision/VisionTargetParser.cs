using System.Text.Json;
using GanderAI.App.Capture;

namespace GanderAI.App.Vision;

/// <summary>
/// Reads the guidance payload out of a model reply and converts its boxes into screenshot
/// pixels, so nothing above <see cref="IVisionProvider"/> sees a coordinate convention.
/// </summary>
/// <remarks>
/// Shared by every provider, because the format it parses is the one
/// <see cref="VisionPromptBuilder"/> asks for rather than anything a vendor defines. Naming it
/// after one vendor implied otherwise.
/// </remarks>
/// <remarks>
/// Gemini reports boxes as <c>box_2d: [ymin, xmin, ymax, xmax]</c> normalised to 0-1000.
/// Measured 2026-10-12 against synthetic screens with known rectangles: that convention gave
/// mean IoU 0.91 with centres within 2 pixels, where asking for raw pixels gave mean IoU 0.24
/// with centres 29 to 54 pixels out. The ordering is y-first, which is easy to get backwards
/// and produces targets transposed across the diagonal when it happens.
/// </remarks>
internal static class VisionTargetParser
{
    private const double NormalizedScale = 1000.0;

    /// <summary>
    /// Returns the parsed payload, or null when the reply is ordinary prose. A reply that was
    /// never asked for targets is the normal case, not a failure.
    /// </summary>
    internal static VisionTargetPayload? TryParse(string responseText, int imageWidth, int imageHeight)
    {
        if (string.IsNullOrWhiteSpace(responseText) || imageWidth <= 0 || imageHeight <= 0)
        {
            return null;
        }

        int marker = responseText.IndexOf(GuidanceBlock.Marker, StringComparison.Ordinal);
        if (marker >= 0)
        {
            return ParseMarkedReply(responseText, marker, imageWidth, imageHeight);
        }

        // Models wrap JSON in prose or a code fence despite instructions, so work from the
        // outermost braces rather than requiring the whole reply to be JSON.
        int start = responseText.IndexOf('{');
        int end = responseText.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(responseText[start..(end + 1)]);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("targets", out JsonElement targets)
                || targets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string answer = root.TryGetProperty("answer", out JsonElement a)
                && a.ValueKind == JsonValueKind.String
                    ? a.GetString() ?? string.Empty
                    : string.Empty;

            List<VisionTarget> parsed = [];
            foreach (JsonElement target in targets.EnumerateArray())
            {
                if (TryReadTarget(target, imageWidth, imageHeight) is { } visionTarget)
                {
                    parsed.Add(visionTarget);
                }
            }

            return new VisionTargetPayload(
                string.IsNullOrWhiteSpace(answer) ? responseText.Trim() : answer,
                parsed);
        }
        catch (JsonException)
        {
            // Prose that merely contains braces. The caller falls back to the raw text.
            return null;
        }
    }

    /// <summary>
    /// Answer-first format: prose, the marker, then a JSON array of targets. The answer always
    /// survives: a malformed block costs only the highlight, and says so in the log.
    /// </summary>
    private static VisionTargetPayload ParseMarkedReply(
        string responseText,
        int marker,
        int imageWidth,
        int imageHeight)
    {
        string answer = responseText[..marker].Trim();
        string block = responseText[(marker + GuidanceBlock.Marker.Length)..].Trim();

        // Tolerate a code fence around the block, which models add despite instructions.
        int open = block.IndexOfAny(['[', '{']);
        int close = block.LastIndexOfAny([']', '}']);
        List<VisionTarget> parsed = [];
        GuidanceStatus? status = null;
        ProposedAction? action = null;

        if (open < 0 || close <= open)
        {
            Console.Error.WriteLine("Warning: the guidance block was empty or unreadable; no highlight shown.");
            return new VisionTargetPayload(answer, parsed);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(block[open..(close + 1)]);
            JsonElement root = document.RootElement;
            status = ReadStatus(root);
            action = ReadAction(root);
            JsonElement targets = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("targets", out JsonElement inner)
                    ? inner
                    : root;

            if (targets.ValueKind != JsonValueKind.Array)
            {
                Console.Error.WriteLine("Warning: the guidance block was not a list of targets; no highlight shown.");
                return new VisionTargetPayload(answer, parsed, status, action);
            }

            foreach (JsonElement target in targets.EnumerateArray())
            {
                if (TryReadTarget(target, imageWidth, imageHeight) is { } visionTarget)
                {
                    parsed.Add(visionTarget);
                }
            }
        }
        catch (JsonException exception)
        {
            Console.Error.WriteLine($"Warning: the guidance block was malformed ({exception.Message}); no highlight shown.");
        }

        return new VisionTargetPayload(answer, parsed, status, action);
    }

    /// <summary>Most wheel notches one scroll action may turn.</summary>
    internal const int MaximumScrollNotches = 10;

    /// <summary>
    /// Reads a scroll: a direction, and a number of notches that defaults to 3 and is held to
    /// 1-10, so one approved scroll cannot fling a page to its end.
    /// </summary>
    private static ProposedAction? ReadScroll(JsonElement action, bool risky)
    {
        if (!action.TryGetProperty("direction", out JsonElement direction)
            || direction.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        int sign = direction.GetString()?.Trim().ToLowerInvariant() switch
        {
            "down" => 1,
            "up" => -1,
            _ => 0
        };
        if (sign == 0)
        {
            return null;
        }

        int notches = action.TryGetProperty("amount", out JsonElement amount)
            && amount.ValueKind == JsonValueKind.Number
            && amount.TryGetInt32(out int requested)
                ? requested
                : 3;

        return new ProposedAction(
            ActionKind.Scroll,
            FlaggedRisky: risky,
            ScrollNotches: sign * Math.Clamp(notches, 1, MaximumScrollNotches));
    }

    /// <summary>
    /// Reads a proposed action. Anything malformed is null, which leaves the step for the user
    /// to do by hand: an action Gander AI is unsure of must never be guessed into one it performs.
    /// </summary>
    private static ProposedAction? ReadAction(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("action", out JsonElement action)
            || action.ValueKind != JsonValueKind.Object
            || !action.TryGetProperty("type", out JsonElement type)
            || type.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        bool risky = root.TryGetProperty("risk", out JsonElement risk)
            && risk.ValueKind == JsonValueKind.String
            && !string.Equals(risk.GetString()?.Trim(), "none", StringComparison.OrdinalIgnoreCase);

        switch (type.GetString()?.Trim().ToLowerInvariant())
        {
            case "click":
                bool right = action.TryGetProperty("button", out JsonElement button)
                    && button.ValueKind == JsonValueKind.String
                    && string.Equals(button.GetString()?.Trim(), "right", StringComparison.OrdinalIgnoreCase);
                return new ProposedAction(right ? ActionKind.RightClick : ActionKind.Click, FlaggedRisky: risky);
            case "wait":
                return new ProposedAction(ActionKind.Wait);
            case "key":
                return action.TryGetProperty("keys", out JsonElement keys)
                    && keys.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(keys.GetString())
                        ? new ProposedAction(ActionKind.Key, keys.GetString()!.Trim(), risky)
                        : null;
            case "scroll":
                return ReadScroll(action, risky);
            case "type":
                // Not trimmed: the text is shown for approval and typed exactly as proposed.
                return action.TryGetProperty("text", out JsonElement text)
                    && text.ValueKind == JsonValueKind.String
                    && !string.IsNullOrEmpty(text.GetString())
                        ? new ProposedAction(ActionKind.Type, FlaggedRisky: risky, Text: text.GetString())
                        : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Reads a walkthrough step's status. Anything unrecognised is null rather than a guess:
    /// the caller then treats the reply as a step, which waits for the user instead of ending.
    /// </summary>
    private static GuidanceStatus? ReadStatus(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("status", out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString()?.Trim().ToLowerInvariant() switch
        {
            "step" => GuidanceStatus.Step,
            "done" => GuidanceStatus.Done,
            "stuck" => GuidanceStatus.Stuck,
            _ => null
        };
    }

    private static VisionTarget? TryReadTarget(JsonElement target, int imageWidth, int imageHeight)
    {
        if (target.ValueKind != JsonValueKind.Object
            || !target.TryGetProperty("box_2d", out JsonElement box)
            || box.ValueKind != JsonValueKind.Array
            || box.GetArrayLength() != 4)
        {
            return null;
        }

        double[] values = new double[4];
        int index = 0;
        foreach (JsonElement value in box.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Number)
            {
                return null;
            }

            values[index++] = value.GetDouble();
        }

        // box_2d is y-first: ymin, xmin, ymax, xmax.
        int left = ToPixels(values[1], imageWidth);
        int top = ToPixels(values[0], imageHeight);
        int right = ToPixels(values[3], imageWidth);
        int bottom = ToPixels(values[2], imageHeight);

        if (right <= left || bottom <= top)
        {
            return null;
        }

        string label = target.TryGetProperty("label", out JsonElement l)
            && l.ValueKind == JsonValueKind.String
                ? l.GetString() ?? string.Empty
                : string.Empty;

        return new VisionTarget(label, new PhysicalScreenBounds(left, top, right - left, bottom - top));
    }

    /// <summary>Converts one normalised coordinate, clamped to the image.</summary>
    private static int ToPixels(double normalized, int extent)
    {
        double scaled = normalized / NormalizedScale * extent;
        return (int)Math.Round(Math.Clamp(scaled, 0, extent));
    }
}

/// <summary>The answer text and located elements from one guidance reply.</summary>
internal sealed record VisionTargetPayload(
    string Answer,
    IReadOnlyList<VisionTarget> Targets,
    GuidanceStatus? Status = null,
    ProposedAction? Action = null);
