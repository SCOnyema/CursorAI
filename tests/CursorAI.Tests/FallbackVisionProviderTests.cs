using System.Net;
using System.Net.Http;
using System.Text;
using CursorAI.App.Capture;
using CursorAI.App.Vision;

namespace CursorAI.Tests;

public class FallbackVisionProviderTests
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

    private static FallbackVisionProvider Chain(params FakeProvider[] providers) =>
        new([.. providers.Select(p => (p.Name, (IVisionProvider)p))]);

    [Fact]
    public async Task WhenTheChosenProviderAnswers_NoBackupIsContacted()
    {
        FakeProvider claude = new("claude");
        FakeProvider openai = new("openai");
        using FallbackVisionProvider provider = Chain(claude, openai);

        VisionResult result = await provider.AnalyzeAsync(Request(), CancellationToken.None);

        Assert.Equal("claude", result.ResponseText);
        Assert.Equal("claude", result.AnsweredBy);
        Assert.Null(result.FallbackNote);
        Assert.Equal(0, openai.Calls);
    }

    [Fact]
    public async Task WhenTheChosenProviderIsUnavailable_TheNextOneAnswersAndSaysSo()
    {
        FakeProvider claude = new("claude") { Failure = new VisionProviderUnavailableException("overloaded") };
        FakeProvider openai = new("openai");
        using FallbackVisionProvider provider = Chain(claude, openai);

        VisionResult result = await provider.AnalyzeAsync(Request(), CancellationToken.None);

        Assert.Equal("openai", result.ResponseText);
        Assert.Equal("openai", result.AnsweredBy);
        Assert.Equal("claude unavailable", result.FallbackNote);
    }

    [Fact]
    public async Task OnceTextHasBeenPassedOn_ABackupNeverStartsTheAnswerAgain()
    {
        // The first sentence may already have been spoken; a backup would repeat it.
        FakeProvider claude = new("claude")
        {
            PartialText = "Click Export. ",
            Failure = new VisionProviderUnavailableException("connection dropped")
        };
        FakeProvider openai = new("openai");
        using FallbackVisionProvider provider = Chain(claude, openai);
        List<string> passedOn = [];

        await Assert.ThrowsAsync<VisionProviderUnavailableException>(
            () => provider.AnalyzeAsync(Request(), passedOn.Add, CancellationToken.None));

        Assert.Equal(["Click Export. "], passedOn);
        Assert.Equal(0, openai.Calls);
    }

    [Fact]
    public async Task BeforeAnyTextIsPassedOn_AStreamingCallerStillGetsABackup()
    {
        FakeProvider claude = new("claude") { Failure = new VisionProviderUnavailableException("overloaded") };
        FakeProvider openai = new("openai");
        using FallbackVisionProvider provider = Chain(claude, openai);

        VisionResult result = await provider.AnalyzeAsync(Request(), _ => { }, CancellationToken.None);

        Assert.Equal("openai", result.AnsweredBy);
    }

    [Fact]
    public async Task AnOrdinaryFailure_IsNotSentToABackup()
    {
        // A bad key, a bad request or a refusal would not be fixed by another vendor, so the
        // screen must not be sent to one.
        FakeProvider claude = new("claude") { Failure = new InvalidOperationException("invalid x-api-key") };
        FakeProvider openai = new("openai");
        using FallbackVisionProvider provider = Chain(claude, openai);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.Contains("invalid x-api-key", exception.Message);
        Assert.Equal(0, openai.Calls);
    }

    [Fact]
    public async Task WhenEveryProviderIsUnavailable_TheErrorNamesThemAll()
    {
        FakeProvider claude = new("claude") { Failure = new VisionProviderUnavailableException("overloaded") };
        FakeProvider openai = new("openai") { Failure = new VisionProviderUnavailableException("rate limited") };
        using FallbackVisionProvider provider = Chain(claude, openai);

        VisionProviderUnavailableException exception =
            await Assert.ThrowsAsync<VisionProviderUnavailableException>(
                () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.Contains("claude, openai", exception.Message);
        Assert.Contains("rate limited", exception.Message);
    }

    [Fact]
    public async Task Cancellation_StopsTheChainRatherThanTryingTheNextProvider()
    {
        FakeProvider claude = new("claude") { Failure = new OperationCanceledException() };
        FakeProvider openai = new("openai");
        using FallbackVisionProvider provider = Chain(claude, openai);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.Equal(0, openai.Calls);
    }

    [Fact]
    public void Dispose_DisposesEveryProviderInTheChain()
    {
        FakeProvider claude = new("claude");
        FakeProvider openai = new("openai");

        Chain(claude, openai).Dispose();

        Assert.True(claude.IsDisposed);
        Assert.True(openai.IsDisposed);
    }

    [Theory]
    [InlineData("claude", null, "claude|")]
    [InlineData("claude", "openai, gemini", "claude|openai,gemini")]
    [InlineData(" Claude ", "OPENAI;openai claude", "claude|openai")]
    [InlineData(null, "claude", "gemini|claude")]
    public void FormatSelection_NormalisesDedupesAndDropsTheChosenProvider(
        string? primary, string? fallbacks, string expected)
    {
        Assert.Equal(expected, VisionProviderFactory.FormatSelection(primary, fallbacks));
    }

    [Fact]
    public void CreateFromSelection_WithoutBackups_IsExactlyTheChosenProvider()
    {
        using IVisionProvider provider = VisionProviderFactory.CreateFromSelection("claude|");

        Assert.IsType<ClaudeVisionProvider>(provider);
    }

    [Fact]
    public void CreateFromSelection_WithBackups_BuildsAChain()
    {
        using IVisionProvider provider = VisionProviderFactory.CreateFromSelection("claude|openai");

        Assert.IsType<FallbackVisionProvider>(provider);
        Assert.Contains("backed up by openai", provider.Description);
    }

    [Fact]
    public void CreateFromSelection_WithAnUnknownBackup_FailsRatherThanIgnoringIt()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => VisionProviderFactory.CreateFromSelection("claude|mistral"));

        Assert.Contains("mistral", exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limit_error", true)]
    [InlineData((HttpStatusCode)529, "overloaded_error", true)]
    [InlineData(HttpStatusCode.InternalServerError, "api_error", true)]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_error", false)]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", false)]
    public async Task Claude_ReportsOnlyTemporaryFailuresAsUnavailable(
        HttpStatusCode status, string errorType, bool expectUnavailable)
    {
        string body = $$"""{"type":"error","error":{"type":"{{errorType}}","message":"test"} }""";
        using HttpClient http = new(new StatusHandler(status, body));
        using ClaudeVisionProvider provider = new(http, "k", "claude-opus-5-5", maxRetries: 0);

        InvalidOperationException exception = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.Equal(expectUnavailable, exception is VisionProviderUnavailableException);
    }

    [Fact]
    public async Task Compatible_ABadRequestIsNotReportedAsUnavailable()
    {
        using HttpClient http = new(new StatusHandler(HttpStatusCode.BadRequest, "bad model"));
        using OpenAICompatibleVisionProvider provider = new(http, "http://localhost:1/v1", "m", null);

        InvalidOperationException exception = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.IsNotType<VisionProviderUnavailableException>(exception);
    }

    [Fact]
    public async Task Compatible_AnUnreachableEndpointIsReportedAsUnavailable()
    {
        using HttpClient http = new(new ThrowingHandler());
        using OpenAICompatibleVisionProvider provider = new(http, "http://localhost:1/v1", "m", null);

        await Assert.ThrowsAsync<VisionProviderUnavailableException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(429, true)]
    [InlineData(503, true)]
    [InlineData(401, false)]
    [InlineData(400, false)]
    public void OpenAi_ClassifiesStatusCodes(int status, bool transient)
    {
        Assert.Equal(transient, OpenAIVisionProvider.IsTransient(status));
    }

    private sealed class FakeProvider(string name) : IVisionProvider
    {
        internal string Name { get; } = name;

        internal Exception? Failure { get; init; }

        internal int Calls { get; private set; }

        internal bool IsDisposed { get; private set; }

        public string Description => $"fake {Name}";

        /// <summary>Text passed on before <see cref="Failure"/> is thrown, as a stream would.</summary>
        internal string? PartialText { get; init; }

        public Task<VisionResult> AnalyzeAsync(
            VisionRequest request,
            Action<string>? onTextDelta,
            CancellationToken cancellationToken)
        {
            if (PartialText is not null)
            {
                onTextDelta?.Invoke(PartialText);
            }

            return AnalyzeAsync(request, cancellationToken);
        }

        public Task<VisionResult> AnalyzeAsync(VisionRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Failure is null
                ? Task.FromResult(new VisionResult(Name))
                : Task.FromException<VisionResult>(Failure);
        }

        public void Dispose() => IsDisposed = true;
    }

    private sealed class StatusHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }
}
