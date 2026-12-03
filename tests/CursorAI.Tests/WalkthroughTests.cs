using System.Windows;
using CursorAI.App.Capture;
using CursorAI.App.Configuration;
using CursorAI.App.Ui;
using CursorAI.App.Vision;
using CursorAI.App.Walkthroughs;

namespace CursorAI.Tests;

public class WalkthroughIntentTests
{
    [Theory]
    [InlineData("Show me how to export this as a PDF")]
    [InlineData("show me how I can turn on dark mode")]
    [InlineData("Can you walk me through setting up a printer?")]
    [InlineData("Okay, please guide me to the display settings")]
    [InlineData("  take me through adding a signature ")]
    [InlineData("Could you step me through it")]
    public void RecognisesRequestsToBeLedThroughATask(string question)
    {
        Assert.True(WalkthroughIntent.IsWalkthroughRequest(question));
    }

    [Theory]
    [InlineData("Show me what this button does")]
    [InlineData("How do I export this as a PDF?")]
    [InlineData("What is the guide icon for?")]
    [InlineData("Explain the walkthrough option")]
    [InlineData("")]
    [InlineData(null)]
    public void LeavesOrdinaryQuestionsAlone(string? question)
    {
        Assert.False(WalkthroughIntent.IsWalkthroughRequest(question));
    }
}

public class WalkthroughRunnerTests
{
    private static WalkthroughStep Step(string text) =>
        new(text, [new VisionTarget(text, new PhysicalScreenBounds(0, 0, 10, 10))], GuidanceStatus.Step);

    private static WalkthroughStep Done(string text) => new(text, [], GuidanceStatus.Done);

    [Fact]
    public async Task GivesStepsUntilTheGoalIsReached_WaitingForTheUserAfterEach()
    {
        ScriptedHost host = new(Step("Click File."), Step("Click Export."), Done("It's exported."));

        WalkthroughOutcome outcome = await WalkthroughRunner.RunAsync("export", host, CancellationToken.None);

        Assert.Equal(WalkthroughOutcome.Completed, outcome);
        Assert.Equal(2, host.Waits);
        Assert.Equal(3, host.Contexts.Count);
    }

    [Fact]
    public async Task EachRequestCarriesTheGoalAndTheStepsAlreadyGiven()
    {
        ScriptedHost host = new(Step("Click File."), Step("Click Export."), Done("Done."));

        await WalkthroughRunner.RunAsync("export a PDF", host, CancellationToken.None);

        Assert.All(host.Contexts, c => Assert.Equal("export a PDF", c.Goal));
        Assert.Empty(host.Contexts[0].CompletedSteps);
        Assert.Equal(["Click File."], host.Contexts[1].CompletedSteps);
        Assert.Equal(["Click File.", "Click Export."], host.Contexts[2].CompletedSteps);
    }

    [Fact]
    public async Task StopsWhenTheModelIsStuck_WithoutWaiting()
    {
        ScriptedHost host = new(new WalkthroughStep("I can't see an Export option.", [], GuidanceStatus.Stuck));

        WalkthroughOutcome outcome = await WalkthroughRunner.RunAsync("export", host, CancellationToken.None);

        Assert.Equal(WalkthroughOutcome.Stuck, outcome);
        Assert.Equal(0, host.Waits);
    }

    [Fact]
    public async Task StopsWhenTheSameStepComesBackThreeTimesInARow()
    {
        ScriptedHost host = new(Step("Click File."), Step("click file. "), Step("Click File."), Step("Never reached."));

        WalkthroughOutcome outcome = await WalkthroughRunner.RunAsync("export", host, CancellationToken.None);

        Assert.Equal(WalkthroughOutcome.Repeating, outcome);
        Assert.Equal(3, host.Contexts.Count);
        Assert.Equal(2, host.Waits);
    }

    [Fact]
    public async Task ARepeatedStepThatThenChanges_KeepsGoing()
    {
        ScriptedHost host = new(Step("Click File."), Step("Click File."), Step("Click Export."), Done("Done."));

        Assert.Equal(
            WalkthroughOutcome.Completed,
            await WalkthroughRunner.RunAsync("export", host, CancellationToken.None));
    }

    [Fact]
    public async Task NeverSendsMoreThanTheStepLimit()
    {
        ScriptedHost host = new([.. Enumerable.Range(1, 20).Select(i => Step($"Step {i}."))]);

        WalkthroughOutcome outcome = await WalkthroughRunner.RunAsync("export", host, CancellationToken.None, maximumSteps: 4);

        Assert.Equal(WalkthroughOutcome.StepLimit, outcome);
        Assert.Equal(4, host.Contexts.Count);
    }

    [Fact]
    public async Task CancellingWhileWaitingForTheUser_EndsTheWalkthrough()
    {
        using CancellationTokenSource cancel = new();
        ScriptedHost host = new(Step("Click File."), Step("Never asked.")) { WaitForever = true };

        Task<WalkthroughOutcome> run = WalkthroughRunner.RunAsync("export", host, cancel.Token);
        await host.WaitStarted.Task;
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Single(host.Contexts);
    }

    private sealed class ScriptedHost(params WalkthroughStep[] steps) : IWalkthroughHost
    {
        private int _next;

        internal List<WalkthroughContext> Contexts { get; } = [];

        internal int Waits { get; private set; }

        internal bool WaitForever { get; init; }

        internal TaskCompletionSource WaitStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<WalkthroughStep> RunStepAsync(WalkthroughContext context, CancellationToken cancellationToken)
        {
            Contexts.Add(context);
            return Task.FromResult(steps[_next++]);
        }

        public async Task WaitForUserAsync(WalkthroughStep step, CancellationToken cancellationToken)
        {
            Waits++;
            WaitStarted.TrySetResult();
            if (WaitForever)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
        }
    }
}

public class ClickDetectorTests
{
    private static readonly PhysicalScreenBounds Button = new(100, 100, 80, 30);

    private static PhysicalScreenPoint At(int x, int y) => new(x, y);

    [Fact]
    public void APressAndReleaseOnTheTarget_CountsOnceOnRelease()
    {
        ClickDetector detector = new([Button], margin: 0);

        Assert.False(detector.Observe(false, At(10, 10)));
        Assert.False(detector.Observe(true, At(120, 110)));
        Assert.False(detector.Observe(true, At(120, 110)));
        Assert.True(detector.Observe(false, At(120, 110)));
        Assert.False(detector.Observe(false, At(120, 110)));
    }

    [Fact]
    public void WhereTheButtonIsReleased_DoesNotMatter()
    {
        // A menu that opens under the cursor moves what is beneath it before the release.
        ClickDetector detector = new([Button], margin: 0);

        detector.Observe(false, At(0, 0));
        detector.Observe(true, At(120, 110));

        Assert.True(detector.Observe(false, At(400, 400)));
    }

    [Fact]
    public void AClickElsewhere_DoesNotCount()
    {
        ClickDetector detector = new([Button], margin: 0);

        detector.Observe(false, At(0, 0));
        detector.Observe(true, At(10, 10));

        Assert.False(detector.Observe(false, At(120, 110)));
    }

    [Fact]
    public void AButtonAlreadyHeldWhenWatchingStarts_IsIgnored()
    {
        ClickDetector detector = new([Button], margin: 0);

        Assert.False(detector.Observe(true, At(120, 110)));
        Assert.False(detector.Observe(false, At(120, 110)));
    }

    [Fact]
    public void ANearMissWithinTheMargin_Counts()
    {
        ClickDetector detector = new([Button], margin: 8);

        detector.Observe(false, At(0, 0));
        detector.Observe(true, At(186, 135));

        Assert.True(detector.Observe(false, At(186, 135)));
    }
}

public class PanelPlacementTests
{
    private static readonly Rect WorkArea = new(0, 0, 1920, 1040);

    [Fact]
    public void APanelClearOfEveryTarget_StaysWhereItIs()
    {
        Assert.Null(PanelPlacement.AwayFrom(new Rect(1000, 500, 400, 200), WorkArea, [new Rect(10, 10, 50, 20)]));
    }

    [Fact]
    public void APanelCoveringTheTarget_MovesToTheBottomRightCorner()
    {
        Rect? moved = PanelPlacement.AwayFrom(new Rect(100, 100, 400, 200), WorkArea, [new Rect(150, 150, 60, 20)]);

        Assert.Equal(new Rect(1920 - 12 - 400, 1040 - 12 - 200, 400, 200), moved);
    }

    [Fact]
    public void WhenTheBottomRightIsTaken_TheNextClearCornerIsUsed()
    {
        Rect? moved = PanelPlacement.AwayFrom(
            new Rect(1500, 830, 400, 200),
            WorkArea,
            [new Rect(1600, 900, 60, 20)]);

        Assert.Equal(new Rect(12, 1040 - 12 - 200, 400, 200), moved);
    }
}

public class WalkthroughProtocolTests
{
    private static VisionRequest Request(WalkthroughContext walkthrough) => new(
        walkthrough.Goal,
        new byte[] { 1 },
        1000,
        1000,
        DateTimeOffset.UnixEpoch,
        new CapturedMonitorInfo(new PhysicalScreenBounds(0, 0, 1000, 1000), new PhysicalScreenBounds(0, 0, 1000, 1000), true),
        new PhysicalScreenPoint(1, 1),
        new PhysicalScreenPoint(1, 1),
        new ForegroundWindowInfo(1, "Editor", "editor"),
        requestsTargets: true,
        history: [new ConversationTurn("an older question", "an older answer", DateTimeOffset.UnixEpoch)],
        walkthrough: walkthrough);

    [Fact]
    public void TheStepPromptAsksForOneStepAndAStatus_WithTheGoalAndStepsSoFar()
    {
        string prompt = VisionPromptBuilder.Build(Request(new("show me how to export a PDF", ["Click File.", "Click Export."])));

        Assert.Contains("single next step", prompt);
        Assert.Contains("show me how to export a PDF", prompt);
        Assert.Contains("1. Click File.", prompt);
        Assert.Contains("2. Click Export.", prompt);
        Assert.Contains("\"status\"", prompt);
        Assert.Contains(GuidanceBlock.Marker, prompt);
        Assert.DoesNotContain("short numbered steps", prompt);
        Assert.DoesNotContain("an older question", prompt);
    }

    [Fact]
    public void TheFirstStepPrompt_SaysNoStepsHaveBeenGiven()
    {
        Assert.Contains("this is the first", VisionPromptBuilder.Build(Request(new("guide me", []))));
    }

    [Theory]
    [InlineData("step", GuidanceStatus.Step)]
    [InlineData("done", GuidanceStatus.Done)]
    [InlineData(" Stuck ", GuidanceStatus.Stuck)]
    public void TheStepStatusIsRead(string written, GuidanceStatus expected)
    {
        string reply = $"Click File.\n{GuidanceBlock.Marker}\n{{\"status\":\"{written}\",\"targets\":[{{\"label\":\"File\",\"box_2d\":[0,0,50,80]}}]}}";

        VisionTargetPayload payload = VisionTargetParser.TryParse(reply, 1000, 1000)!;

        Assert.Equal(expected, payload.Status);
        Assert.Equal("Click File.", payload.Answer);
        Assert.Single(payload.Targets);
    }

    [Theory]
    [InlineData("{\"status\":\"finished\",\"targets\":[]}")]
    [InlineData("[]")]
    [InlineData("{\"targets\":[]}")]
    public void AMissingOrUnknownStatus_IsNull(string block)
    {
        VisionTargetPayload payload = VisionTargetParser.TryParse($"Click File.\n{GuidanceBlock.Marker}\n{block}", 1000, 1000)!;

        Assert.Null(payload.Status);
    }

    [Fact]
    public void TheDisclosureMentionsWalkthroughScreenshots()
    {
        Assert.Contains("walk you through", PrivacyConsent.DisclosureText);
        Assert.Contains("12 steps", PrivacyConsent.DisclosureText);
        Assert.Equal(WalkthroughRunner.DefaultMaximumSteps, 12);
    }
}
