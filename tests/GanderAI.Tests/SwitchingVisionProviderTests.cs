using GanderAI.App.Capture;
using GanderAI.App.Vision;

namespace GanderAI.Tests;

public class SwitchingVisionProviderTests
{
    private static VisionRequest Request() => new(
        "What is this?",
        new byte[] { 1 },
        10,
        10,
        DateTimeOffset.UnixEpoch,
        new CapturedMonitorInfo(
            new PhysicalScreenBounds(0, 0, 10, 10),
            new PhysicalScreenBounds(0, 0, 10, 10),
            true),
        new PhysicalScreenPoint(1, 1),
        new PhysicalScreenPoint(1, 1),
        new ForegroundWindowInfo(1, "Editor", "editor"));

    private sealed class Harness
    {
        internal string? Configured { get; set; }

        internal List<FakeProvider> Built { get; } = [];

        internal HashSet<string> Unbuildable { get; } = [];

        internal SwitchingVisionProvider Create() => new(() => Configured, name =>
        {
            if (name is not null && Unbuildable.Contains(name))
            {
                throw new InvalidOperationException($"cannot build {name}");
            }

            FakeProvider provider = new(name!);
            Built.Add(provider);
            return provider;
        });
    }

    [Fact]
    public async Task AnalyzeAsync_UsesTheConfiguredProvider()
    {
        Harness harness = new() { Configured = "claude" };
        using SwitchingVisionProvider provider = harness.Create();

        VisionResult result = await provider.AnalyzeAsync(Request(), CancellationToken.None);

        Assert.Equal("claude", result.ResponseText);
    }

    [Fact]
    public void Constructor_WithNothingConfigured_UsesTheDefault()
    {
        Harness harness = new();
        using SwitchingVisionProvider provider = harness.Create();

        Assert.Equal(VisionProviderFactory.DefaultProviderName, provider.CurrentName);
    }

    [Fact]
    public async Task AChangedSelection_AppliesToTheNextRequestWithoutARestart()
    {
        Harness harness = new() { Configured = "gemini" };
        using SwitchingVisionProvider provider = harness.Create();

        harness.Configured = "Claude ";
        VisionResult result = await provider.AnalyzeAsync(Request(), CancellationToken.None);

        Assert.Equal("claude", result.ResponseText);
        Assert.True(harness.Built[0].IsDisposed);
    }

    [Fact]
    public void Refresh_SwitchesImmediatelyAndReportsWhetherAnythingChanged()
    {
        Harness harness = new() { Configured = "gemini" };
        using SwitchingVisionProvider provider = harness.Create();

        Assert.False(provider.Refresh());

        harness.Configured = "openai";
        Assert.True(provider.Refresh());
        Assert.Equal("fake openai", provider.Description);
        Assert.Equal(2, harness.Built.Count);
    }

    [Fact]
    public async Task ARequestInFlight_KeepsItsProviderUntilItFinishes()
    {
        // A change saved mid-question must not dispose the transport that question is using.
        Harness harness = new() { Configured = "gemini" };
        using SwitchingVisionProvider provider = harness.Create();
        FakeProvider gemini = harness.Built[0];
        gemini.Gate = new TaskCompletionSource();

        Task<VisionResult> inFlight = provider.AnalyzeAsync(Request(), CancellationToken.None);
        harness.Configured = "claude";
        Assert.True(provider.Refresh());

        Assert.False(gemini.IsDisposed);
        gemini.Gate.SetResult();
        VisionResult result = await inFlight;

        Assert.Equal("gemini", result.ResponseText);
        Assert.True(gemini.IsDisposed);
    }

    [Fact]
    public async Task AProviderThatCannotBeBuilt_FailsTheRequestRatherThanFallingBack()
    {
        // Selection, never fallback: sending to the old vendor after the user picked a new one
        // would put their screen somewhere they did not choose.
        Harness harness = new() { Configured = "gemini" };
        using SwitchingVisionProvider provider = harness.Create();

        harness.Unbuildable.Add("claude");
        harness.Configured = "claude";

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.Contains("cannot build claude", exception.Message);
        Assert.Equal(0, harness.Built[0].Calls);
        Assert.False(harness.Built[0].IsDisposed);
    }

    [Fact]
    public void AMisconfiguredProviderAtStartup_StillStopsStartup()
    {
        Harness harness = new() { Configured = "claude" };
        harness.Unbuildable.Add("claude");

        Assert.Throws<InvalidOperationException>(() => harness.Create());
    }

    [Fact]
    public void Dispose_DisposesTheCurrentProvider()
    {
        Harness harness = new() { Configured = "gemini" };
        SwitchingVisionProvider provider = harness.Create();

        provider.Dispose();

        Assert.True(harness.Built[0].IsDisposed);
    }

    private sealed class FakeProvider(string name) : IVisionProvider
    {
        internal bool IsDisposed { get; private set; }

        internal int Calls { get; private set; }

        internal TaskCompletionSource? Gate { get; set; }

        public string Description => $"fake {name}";

        public async Task<VisionResult> AnalyzeAsync(VisionRequest request, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            Calls++;
            if (Gate is not null)
            {
                await Gate.Task;
            }

            return new VisionResult(name);
        }

        public void Dispose() => IsDisposed = true;
    }
}
