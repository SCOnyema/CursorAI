using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CursorAI.App.Capture;
using CursorAI.App.Configuration;
using CursorAI.App.Vision;

namespace CursorAI.Tests;

public class ClaudeVisionProviderTests
{
    private const string Key = "sk-ant-a-recognisable-secret";
    private const string Model = "claude-opus-5-5";

    private static readonly byte[] Image = [0x89, 0x50, 0x4E, 0x47];

    private static VisionRequest Request() => new(
        "What is under my cursor?",
        Image,
        1920,
        1080,
        DateTimeOffset.UnixEpoch,
        new CapturedMonitorInfo(
            new PhysicalScreenBounds(0, 0, 1920, 1080),
            new PhysicalScreenBounds(0, 0, 1920, 1040),
            true),
        new PhysicalScreenPoint(400, 430),
        new PhysicalScreenPoint(400, 430),
        new ForegroundWindowInfo(1, "Editor", "editor"),
        requestsTargets: true);

    private static ClaudeVisionProvider Create(StubHandler handler) =>
        new(new HttpClient(handler), Key, Model);

    [Fact]
    public async Task AnalyzeAsync_JoinsStreamedTextAndReportsModelAndUsage()
    {
        StubHandler handler = new(HttpStatusCode.OK, Stream("end_turn", "A tool", "bar with ", "Save."));
        using ClaudeVisionProvider provider = Create(handler);

        VisionResult result = await provider.AnalyzeAsync(Request(), CancellationToken.None);

        Assert.Equal("A toolbar with Save.", result.ResponseText);
        Assert.Equal(Model, result.Model);
        Assert.Equal(1500, result.Usage?.InputTokens);
        Assert.Equal(42, result.Usage?.OutputTokens);
        Assert.Equal(1542, result.Usage?.TotalTokens);
    }

    [Fact]
    public async Task AnalyzeAsync_PassesEachPieceOfTextOnAsItArrives()
    {
        StubHandler handler = new(HttpStatusCode.OK, Stream("end_turn", "A tool", "bar with ", "Save."));
        using ClaudeVisionProvider provider = Create(handler);
        List<string> pieces = [];

        VisionResult result = await provider.AnalyzeAsync(Request(), pieces.Add, CancellationToken.None);

        Assert.Equal(["A tool", "bar with ", "Save."], pieces);
        Assert.Equal("A toolbar with Save.", result.ResponseText);
    }

    [Fact]
    public async Task AnalyzeAsync_SendsTheScreenshotPromptAndKeyToTheMessagesEndpoint()
    {
        StubHandler handler = new(HttpStatusCode.OK, Stream("end_turn", "Fine."));
        using ClaudeVisionProvider provider = Create(handler);

        await provider.AnalyzeAsync(Request(), CancellationToken.None);

        Assert.EndsWith("/v1/messages", handler.LastUri?.AbsolutePath);
        Assert.Equal(Key, handler.LastApiKey);

        using JsonDocument body = JsonDocument.Parse(handler.LastBody!);
        JsonElement root = body.RootElement;
        Assert.Equal(Model, root.GetProperty("model").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());

        JsonElement content = root.GetProperty("messages")[0].GetProperty("content");
        JsonElement source = content[0].GetProperty("source");
        Assert.Equal("image", content[0].GetProperty("type").GetString());
        Assert.Equal("base64", source.GetProperty("type").GetString());
        Assert.Equal("image/png", source.GetProperty("media_type").GetString());
        Assert.Equal(Convert.ToBase64String(Image), source.GetProperty("data").GetString());
        Assert.Contains("What is under my cursor?", content[1].GetProperty("text").GetString());
    }

    [Fact]
    public async Task AnalyzeAsync_OptsIntoServerSideRefusalFallbacks()
    {
        // Without fallbacks a safety-classifier decline simply stops; with them Anthropic
        // re-serves the request on a fallback model inside the same call.
        StubHandler handler = new(HttpStatusCode.OK, Stream("end_turn", "Fine."));
        using ClaudeVisionProvider provider = Create(handler);

        await provider.AnalyzeAsync(Request(), CancellationToken.None);

        using JsonDocument body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal("default", body.RootElement.GetProperty("fallbacks").GetString());
        Assert.Contains("server-side-fallback-2026-07-01", handler.LastBetaHeader);
    }

    [Fact]
    public async Task AnalyzeAsync_ExtractsGuidanceTargetsUsingTheSharedParser()
    {
        const string answer =
            "{\\\"answer\\\":\\\"The Export button.\\\",\\\"targets\\\":[{\\\"label\\\":\\\"Export PDF\\\",\\\"box_2d\\\":[369,155,429,262]}]}";
        StubHandler handler = new(HttpStatusCode.OK, Stream("end_turn", answer));
        using ClaudeVisionProvider provider = Create(handler);

        VisionResult result = await provider.AnalyzeAsync(Request(), CancellationToken.None);

        Assert.Equal("The Export button.", result.ResponseText);
        VisionTarget target = Assert.Single(result.Targets!);
        Assert.Equal("Export PDF", target.Label);
    }

    [Fact]
    public async Task AnalyzeAsync_OnARefusal_SaysClaudeDeclinedRatherThanReturningNothing()
    {
        StubHandler handler = new(HttpStatusCode.OK, Stream("refusal"));
        using ClaudeVisionProvider provider = Create(handler);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.Contains("declined", exception.Message);
    }

    [Fact]
    public async Task AnalyzeAsync_OnAnEmptyAnswer_ReportsTheStopReason()
    {
        StubHandler handler = new(HttpStatusCode.OK, Stream("max_tokens"));
        using ClaudeVisionProvider provider = Create(handler);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.Contains("max_tokens", exception.Message);
    }

    [Fact]
    public async Task AnalyzeAsync_OnAnAuthenticationError_ReportsItWithoutTheKey()
    {
        string error = $$$"""
            {"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key {{{Key}}}"}}
            """;
        StubHandler handler = new(HttpStatusCode.Unauthorized, error, "application/json");
        using ClaudeVisionProvider provider = Create(handler);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.AnalyzeAsync(Request(), CancellationToken.None));

        Assert.Contains("Anthropic API", exception.Message);
        Assert.Contains("Unauthorized", exception.Message);
        Assert.DoesNotContain(Key, exception.Message);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void WarmUp_DoesItsSetupWithoutContactingTheNetwork()
    {
        // The disclosure promises nothing leaves the machine until the user asks, so warming
        // the SDK at startup must stay local.
        StubHandler handler = new(HttpStatusCode.OK, Stream("end_turn", "unused"));
        using ClaudeVisionProvider provider = Create(handler);

        provider.WarmUp();

        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void ResolveModel_DefaultsToTheCurrentOpus()
    {
        Environment.SetEnvironmentVariable(ClaudeVisionProvider.ModelEnvironmentVariable, null);
        AppConfiguration.Update(UserSettings.Empty);

        Assert.Equal("claude-opus-5-5", ClaudeVisionProvider.ResolveModel());
    }

    [Fact]
    public void ResolveModel_UsesTheModelSavedInSettings()
    {
        Environment.SetEnvironmentVariable(ClaudeVisionProvider.ModelEnvironmentVariable, null);
        AppConfiguration.Update(UserSettings.Empty with { ClaudeModel = "claude-haiku-5-5" });

        try
        {
            Assert.Equal("claude-haiku-5-5", ClaudeVisionProvider.ResolveModel());
        }
        finally
        {
            AppConfiguration.Update(UserSettings.Empty);
        }
    }

    /// <summary>
    /// A Messages API event stream in the documented shape. Hand-built rather than recorded;
    /// it covers the events the provider reads: start, text deltas, the final delta, stop.
    /// </summary>
    private static string Stream(string stopReason, params string[] textChunks)
    {
        StringBuilder sse = new();
        void Event(string name, string data) =>
            sse.Append("event: ").Append(name).Append('\n')
               .Append("data: ").Append(data).Append("\n\n");

        Event("message_start", $$$"""
            {"type":"message_start","message":{"id":"msg_test","type":"message","role":"assistant","model":"{{{Model}}}","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":1500,"output_tokens":1} } }
            """);

        if (textChunks.Length > 0)
        {
            Event("content_block_start",
                """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""");
            foreach (string chunk in textChunks)
            {
                Event("content_block_delta", $$$"""
                    {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"{{{chunk}}}"}}
                    """);
            }

            Event("content_block_stop", """{"type":"content_block_stop","index":0}""");
        }

        Event("message_delta", $$$"""
            {"type":"message_delta","delta":{"stop_reason":"{{{stopReason}}}","stop_sequence":null},"usage":{"output_tokens":42}}
            """);
        Event("message_stop", """{"type":"message_stop"}""");
        return sse.ToString();
    }

    private sealed class StubHandler(
        HttpStatusCode status,
        string body,
        string mediaType = "text/event-stream") : HttpMessageHandler
    {
        internal int CallCount { get; private set; }

        internal Uri? LastUri { get; private set; }

        internal string? LastBody { get; private set; }

        internal string? LastApiKey { get; private set; }

        internal string LastBetaHeader { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastUri = request.RequestUri;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            // The SDK has sent the key as x-api-key or as a bearer token depending on version;
            // either is the key reaching Anthropic, which is what matters here.
            LastApiKey = request.Headers.TryGetValues("x-api-key", out IEnumerable<string>? keys)
                ? keys.FirstOrDefault()
                : request.Headers.Authorization?.Parameter;
            LastBetaHeader = request.Headers.TryGetValues("anthropic-beta", out IEnumerable<string>? betas)
                ? string.Join(",", betas)
                : string.Empty;

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType)
            };
        }
    }
}
