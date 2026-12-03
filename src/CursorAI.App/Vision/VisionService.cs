using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using CursorAI.App.Capture;
using CursorAI.App.Diagnostics;

namespace CursorAI.App.Vision;

public sealed class VisionService
{
    private readonly IVisionProvider _provider;

    public VisionService(IVisionProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>
    /// The conversation every request path shares, so a typed follow-up can refer to a spoken
    /// question and the reverse.
    /// </summary>
    public ConversationMemory Conversation { get; } = new();

    /// <summary>
    /// Analyses one captured frame.
    /// </summary>
    /// <param name="requestTargets">
    /// When true, also ask the provider to locate the elements its answer refers to, so visual
    /// guidance can point at them. Opt-in because it roughly triples latency: measured
    /// 2026-10-12, plain description took 25.5s against a real desktop where detection took
    /// 66s to 73s, and each call spends one of a 20-per-day allowance either way.
    /// </param>
    public async Task<VisionResult> AnalyzeAsync(
        string userPrompt,
        CapturedFrame frame,
        bool requestTargets = false,
        CancellationToken cancellationToken = default,
        Action<string>? onTextDelta = null,
        WalkthroughContext? walkthrough = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userPrompt);
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] pngData = EncodePng(frame);
        TurnTimeline.Current?.Mark(TurnStage.ImageEncoded);
        TurnTimeline.Current?.Set("png_bytes", pngData.Length);
        // A walkthrough step carries its own context, the goal and the steps so far, in place
        // of the conversation: earlier questions would only compete with the goal.
        IReadOnlyList<ConversationTurn> history = walkthrough is null
            ? Conversation.Recent(DateTimeOffset.Now)
            : [];
        VisionRequest request = new(
            userPrompt,
            pngData,
            frame.PixelWidth,
            frame.PixelHeight,
            frame.CapturedAt,
            frame.Monitor,
            frame.CursorScreenPosition,
            frame.CursorPositionInImage,
            frame.ForegroundWindow,
            requestTargets || walkthrough is not null,
            history,
            walkthrough);

        // Latency is measured here, not in a provider, so it means the same thing for all of
        // them: everything the user waits through after the frame is captured.
        long startedAt = Stopwatch.GetTimestamp();
        VisionResult result = await _provider.AnalyzeAsync(request, onTextDelta, cancellationToken);

        if ((requestTargets || walkthrough is not null) && result.Targets is null)
        {
            // The answer is still used; only the highlight is lost.
            Console.Error.WriteLine("Warning: the reply carried no guidance block; no highlight shown.");
        }

        // Recorded only once an answer exists: a failed or cancelled question has no answer
        // for a follow-up to refer to.
        // A walkthrough is remembered once, when it finishes, as the goal and the final reply;
        // its individual steps would crowd every other exchange out of the memory.
        if (walkthrough is null)
        {
            Conversation.Record(userPrompt, result.ResponseText, DateTimeOffset.Now);
        }
        else if (result.Status == GuidanceStatus.Done)
        {
            Conversation.Record(walkthrough.Goal, result.ResponseText, DateTimeOffset.Now);
        }
        return result with
        {
            Latency = Stopwatch.GetElapsedTime(startedAt),
            FollowUpTurns = history.Count
        };
    }

    private static byte[] EncodePng(CapturedFrame frame)
    {
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(frame.Image));

        using MemoryStream output = new();
        encoder.Save(output);
        return output.ToArray();
    }
}
