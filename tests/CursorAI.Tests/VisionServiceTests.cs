using System.Windows.Media;
using System.Windows.Media.Imaging;
using CursorAI.App.Capture;
using CursorAI.App.Vision;

namespace CursorAI.Tests;

public class VisionServiceTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public async Task AnalyzeAsync_ForwardsProviderNeutralSnapshotAndReturnsProviderResult()
    {
        DateTimeOffset capturedAt = new(2026, 9, 19, 14, 30, 0, TimeSpan.FromHours(2));
        CapturedMonitorInfo monitor = new(
            new PhysicalScreenBounds(-1920, 0, 1920, 1080),
            new PhysicalScreenBounds(-1920, 0, 1920, 1040),
            false);
        PhysicalScreenPoint cursorScreen = new(-1200, 400);
        PhysicalScreenPoint cursorInImage = new(720, 400);
        ForegroundWindowInfo foreground = new(123, "Design document", "editor");
        CapturedFrame frame = CreateFrame(capturedAt, monitor, cursorScreen, cursorInImage, foreground);
        VisionResult expectedResult = new("Provider response");
        RecordingVisionProvider provider = new(expectedResult);
        VisionService service = new(provider);
        using CancellationTokenSource cancellation = new();

        VisionResult result = await service.AnalyzeAsync("What is under my cursor?", frame, false, cancellation.Token);

        // VisionService stamps latency, so the result is a copy of the provider's.
        Assert.Equal(expectedResult.ResponseText, result.ResponseText);
        Assert.NotNull(result.Latency);
        Assert.True(result.Latency >= TimeSpan.Zero);
        Assert.NotNull(provider.Request);
        Assert.Equal("What is under my cursor?", provider.Request.UserPrompt);
        Assert.Equal("image/png", provider.Request.ImageMediaType);
        Assert.True(provider.Request.EncodedImage.Length > PngSignature.Length);
        Assert.Equal(PngSignature, provider.Request.EncodedImage.Span[..PngSignature.Length].ToArray());
        Assert.Equal(2, provider.Request.ImagePixelWidth);
        Assert.Equal(2, provider.Request.ImagePixelHeight);
        Assert.Equal(capturedAt, provider.Request.CapturedAt);
        Assert.Same(monitor, provider.Request.Monitor);
        Assert.Equal(cursorScreen, provider.Request.CursorScreenPosition);
        Assert.Equal(cursorInImage, provider.Request.CursorPositionInImage);
        Assert.Same(foreground, provider.Request.ForegroundWindow);
        Assert.Equal("Design document", provider.Request.ForegroundWindow.Title);
        Assert.Equal("editor", provider.Request.ForegroundWindow.ProcessName);
        Assert.Equal(cancellation.Token, provider.CancellationToken);
    }

    [Fact]
    public async Task AnalyzeAsync_PreservesUnavailableForegroundMetadata()
    {
        ForegroundWindowInfo foreground = new(0, null, null);
        CapturedFrame frame = CreateFrame(
            DateTimeOffset.UnixEpoch,
            new CapturedMonitorInfo(
                new PhysicalScreenBounds(0, 0, 2, 2),
                new PhysicalScreenBounds(0, 0, 2, 2),
                true),
            new PhysicalScreenPoint(0, 0),
            new PhysicalScreenPoint(0, 0),
            foreground);
        RecordingVisionProvider provider = new(new VisionResult("ok"));
        VisionService service = new(provider);

        await service.AnalyzeAsync("Describe this screen", frame);

        Assert.NotNull(provider.Request);
        Assert.Null(provider.Request.ForegroundWindow.Title);
        Assert.Null(provider.Request.ForegroundWindow.ProcessName);
    }

    [Fact]
    public async Task AWalkthroughStep_CarriesItsContextInsteadOfTheConversation_AndAsksForTargets()
    {
        RecordingVisionProvider provider = new(new VisionResult("Click File.", Status: GuidanceStatus.Step));
        VisionService service = new(provider);
        await service.AnalyzeAsync("An earlier question", SmallFrame());
        WalkthroughContext walkthrough = new("show me how to export", ["Click File."]);

        await service.AnalyzeAsync("show me how to export", SmallFrame(), walkthrough: walkthrough);

        Assert.Same(walkthrough, provider.Request!.Walkthrough);
        Assert.Empty(provider.Request.History);
        Assert.True(provider.Request.RequestsTargets);
    }

    [Fact]
    public async Task AWalkthroughIsRemembered_OnlyOnceItIsDone()
    {
        WalkthroughContext walkthrough = new("show me how to export", []);
        RecordingVisionProvider stepping = new(new VisionResult("Click File.", Status: GuidanceStatus.Step));
        VisionService service = new(stepping);

        await service.AnalyzeAsync("show me how to export", SmallFrame(), walkthrough: walkthrough);
        Assert.Empty(service.Conversation.Recent(DateTimeOffset.Now));

        RecordingVisionProvider finishing = new(new VisionResult("It's exported.", Status: GuidanceStatus.Done));
        VisionService finished = new(finishing);
        await finished.AnalyzeAsync("show me how to export", SmallFrame(), walkthrough: walkthrough);

        ConversationTurn turn = Assert.Single(finished.Conversation.Recent(DateTimeOffset.Now));
        Assert.Equal("show me how to export", turn.Question);
        Assert.Equal("It's exported.", turn.Answer);
    }

    private static CapturedFrame CreateFrame(
        DateTimeOffset capturedAt,
        CapturedMonitorInfo monitor,
        PhysicalScreenPoint cursorScreen,
        PhysicalScreenPoint cursorInImage,
        ForegroundWindowInfo foreground)
    {
        byte[] pixels =
        [
            0x00, 0x00, 0xFF, 0xFF,
            0x00, 0xFF, 0x00, 0xFF,
            0xFF, 0x00, 0x00, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF
        ];
        BitmapSource image = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
        image.Freeze();

        return new CapturedFrame(image, capturedAt, monitor, cursorScreen, cursorInImage, foreground);
    }

    [Fact]
    public async Task AnalyzeAsync_StampsLatencyAndPreservesProviderMetadata()
    {
        VisionResult providerResult = new(
            "Answer",
            "gemini-3.8-flash",
            new VisionUsage(1844, 1702, 74, 68));
        RecordingVisionProvider provider = new(providerResult);
        VisionService service = new(provider);

        CapturedFrame frame = CreateFrame(
            DateTimeOffset.UnixEpoch,
            new CapturedMonitorInfo(
                new PhysicalScreenBounds(0, 0, 1920, 1080),
                new PhysicalScreenBounds(0, 0, 1920, 1040),
                true),
            new PhysicalScreenPoint(10, 10),
            new PhysicalScreenPoint(10, 10),
            new ForegroundWindowInfo(1, "t", "p"));

        VisionResult result = await service.AnalyzeAsync("q", frame, false, CancellationToken.None);

        Assert.Equal("Answer", result.ResponseText);
        Assert.Equal("gemini-3.8-flash", result.Model);
        Assert.Equal(1844, result.Usage!.TotalTokens);
        Assert.NotNull(result.Latency);
    }

    [Fact]
    public async Task AnalyzeAsync_SendsEarlierAnswersWithAFollowUp()
    {
        RecordingVisionProvider provider = new(new VisionResult("Open File, then Export."));
        VisionService service = new(provider);

        VisionResult first = await service.AnalyzeAsync("How do I export?", SmallFrame());
        Assert.Empty(provider.Request!.History);
        Assert.Equal(0, first.FollowUpTurns);

        VisionResult second = await service.AnalyzeAsync("And then?", SmallFrame());

        ConversationTurn turn = Assert.Single(provider.Request!.History);
        Assert.Equal("How do I export?", turn.Question);
        Assert.Equal("Open File, then Export.", turn.Answer);
        Assert.Equal(1, second.FollowUpTurns);
    }

    [Fact]
    public async Task AnalyzeAsync_DoesNotRememberAFailedQuestion()
    {
        // A failed question has no answer for a follow-up to refer to.
        VisionService service = new(new FailingVisionProvider());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.AnalyzeAsync("Will this fail?", SmallFrame()));

        Assert.Empty(service.Conversation.Recent(DateTimeOffset.Now));
    }

    private static CapturedFrame SmallFrame() => CreateFrame(
        DateTimeOffset.UnixEpoch,
        new CapturedMonitorInfo(
            new PhysicalScreenBounds(0, 0, 2, 2),
            new PhysicalScreenBounds(0, 0, 2, 2),
            true),
        new PhysicalScreenPoint(0, 0),
        new PhysicalScreenPoint(0, 0),
        new ForegroundWindowInfo(1, "t", "p"));

    private sealed class FailingVisionProvider : IVisionProvider
    {
        public string Description => "failing test double";

        public void Dispose()
        {
        }

        public Task<VisionResult> AnalyzeAsync(VisionRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("provider failed");
    }

    private sealed class RecordingVisionProvider(VisionResult result) : IVisionProvider
    {
        public string Description => "recording test double";

        public void Dispose()
        {
        }

        internal VisionRequest? Request { get; private set; }

        internal CancellationToken CancellationToken { get; private set; }

        public Task<VisionResult> AnalyzeAsync(VisionRequest request, CancellationToken cancellationToken)
        {
            Request = request;
            CancellationToken = cancellationToken;
            return Task.FromResult(result);
        }
    }
}
