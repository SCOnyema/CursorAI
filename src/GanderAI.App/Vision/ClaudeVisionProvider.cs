using System.Net.Http;
using System.Text;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using GanderAI.App.Configuration;
using GanderAI.App.Diagnostics;

namespace GanderAI.App.Vision;

/// <summary>
/// Vision through Anthropic's Messages API, using the official Anthropic SDK.
/// </summary>
/// <remarks>
/// The response is streamed even though the result is still returned whole. Streaming lets
/// first byte and last byte be measured like the hand-rolled providers do, keeps long
/// thinking-plus-answer responses clear of HTTP timeouts, and leaves the text deltas ready for
/// speaking while the answer is still arriving.
///
/// The beta endpoint is used only for server-side refusal fallbacks: if a safety classifier
/// declines the request, Anthropic re-serves it on a fallback model inside the same call
/// rather than returning nothing.
/// </remarks>
public sealed class ClaudeVisionProvider : IVisionProvider
{
    internal const string ApiKeyEnvironmentVariable = "ANTHROPIC_API_KEY";
    internal const string ModelEnvironmentVariable = "CLAUDE_MODEL";
    internal const string DefaultModel = "claude-opus-5-5";

    /// <summary>
    /// Room for adaptive thinking plus a spoken-length answer. Thinking counts against this cap,
    /// and streaming means a large cap carries no timeout risk.
    /// </summary>
    internal const int MaxOutputTokens = 64000;

    /// <summary>Matches the other providers.</summary>
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(120);

    private readonly object _clientGate = new();
    private readonly HttpClient? _httpClient;
    private readonly string? _fixedApiKey;
    private readonly string? _fixedModel;
    private readonly int _maxRetries = 2;

    private AnthropicClient? _client;
    private string? _clientApiKey;
    private HttpClient? _ownedHttpClient;
    private bool _isDisposed;

    public ClaudeVisionProvider()
    {
    }

    /// <summary>For tests: a fixed transport, key and model, with no configuration lookup.</summary>
    internal ClaudeVisionProvider(HttpClient httpClient, string apiKey, string model, int maxRetries = 2)
    {
        _maxRetries = maxRetries;
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        _fixedApiKey = apiKey;
        _fixedModel = model;
    }

    public string Description => $"Claude ({CurrentModel}) via the Anthropic Messages API";

    private string CurrentModel => _fixedModel ?? ResolveModel();

    public Task<VisionResult> AnalyzeAsync(
        VisionRequest request,
        CancellationToken cancellationToken) => AnalyzeAsync(request, null, cancellationToken);

    public async Task<VisionResult> AnalyzeAsync(
        VisionRequest request,
        Action<string>? onTextDelta,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        AnthropicClient client = GetClient();
        string model = CurrentModel;
        MessageCreateParams parameters = BuildParameters(model, VisionPromptBuilder.Build(request), request);

        TurnTimeline? timeline = TurnTimeline.Current;
        timeline?.Mark(TurnStage.FirstRequestSent);
        timeline?.MarkLatest(TurnStage.RequestSent);

        StringBuilder text = new();
        string? reportedModel = null;
        string? stopReason = null;
        long? inputTokens = null;
        long? outputTokens = null;
        bool firstEvent = true;

        try
        {
            await foreach (BetaRawMessageStreamEvent streamEvent in client.Beta.Messages
                .CreateStreaming(parameters, cancellationToken)
                .WithCancellation(cancellationToken))
            {
                if (firstEvent)
                {
                    timeline?.MarkLatest(TurnStage.ResponseHeaders);
                    timeline?.Mark(TurnStage.FirstByte);
                    firstEvent = false;
                }

                if (streamEvent.TryPickStart(out BetaRawMessageStartEvent? start))
                {
                    reportedModel = start.Message.Model;
                    inputTokens = start.Message.Usage.InputTokens;
                }
                else if (streamEvent.TryPickContentBlockDelta(out BetaRawContentBlockDeltaEvent? delta)
                    && delta.Delta.TryPickText(out BetaTextDelta? textDelta))
                {
                    text.Append(textDelta.Text);
                    onTextDelta?.Invoke(textDelta.Text);
                }
                else if (streamEvent.TryPickDelta(out BetaRawMessageDeltaEvent? messageDelta))
                {
                    stopReason = messageDelta.Delta.StopReason?.Raw();
                    outputTokens = messageDelta.Usage.OutputTokens;
                    inputTokens = messageDelta.Usage.InputTokens ?? inputTokens;
                }
            }
        }
        catch (AnthropicApiException exception)
        {
            // The SDK has already retried what is retryable. What reaches here is the provider's
            // own answer, so it is reported with its status and message, minus any credential.
            string message = DescribeApiError(exception, _clientApiKey);
            throw IsTransient(exception)
                ? new VisionProviderUnavailableException(message, exception)
                : new InvalidOperationException(message, exception);
        }
        catch (HttpRequestException exception)
        {
            throw new VisionProviderUnavailableException(
                "Could not reach the Anthropic API. "
                + GeminiApiErrorDiagnostics.FormatTransportError(exception, _clientApiKey),
                exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new VisionProviderUnavailableException(
                $"The Anthropic API did not answer within {RequestTimeout.TotalSeconds:F0} seconds.",
                exception);
        }

        timeline?.MarkLatest(TurnStage.LastByte);

        return BuildResult(
            text.ToString(),
            stopReason,
            reportedModel ?? model,
            inputTokens,
            outputTokens,
            request.ImagePixelWidth,
            request.ImagePixelHeight);
    }

    /// <summary>
    /// Measured 2026-12-02: the first Claude request after launch spent about 1.4 s before
    /// sending, loading the SDK and building its client and request types; later requests spent
    /// 60 ms. This does that work at startup instead, with a one-byte image and no network.
    /// </summary>
    public void WarmUp()
    {
        try
        {
            GetClient();
        }
        catch (InvalidOperationException)
        {
            // No key yet. The request types still warm below; the client is built on first use.
        }

        VisionRequest probe = new(
            "warm-up",
            new byte[] { 0 },
            1,
            1,
            DateTimeOffset.UnixEpoch,
            new GanderAI.App.Capture.CapturedMonitorInfo(
                new GanderAI.App.Capture.PhysicalScreenBounds(0, 0, 1, 1),
                new GanderAI.App.Capture.PhysicalScreenBounds(0, 0, 1, 1),
                true),
            new GanderAI.App.Capture.PhysicalScreenPoint(0, 0),
            new GanderAI.App.Capture.PhysicalScreenPoint(0, 0),
            new GanderAI.App.Capture.ForegroundWindowInfo(0, "warm-up", "warm-up"));
        _ = BuildParameters(CurrentModel, VisionPromptBuilder.Build(probe), probe).ToString();
    }

    /// <summary>
    /// Separated so the request shape can be asserted without a live endpoint.
    /// </summary>
    internal static MessageCreateParams BuildParameters(
        string model,
        string contextualPrompt,
        VisionRequest request)
    {
        return new MessageCreateParams
        {
            Model = model,
            MaxTokens = MaxOutputTokens,
            // Medium is this model's own default, stated so it is a visible latency lever
            // rather than an inherited one: lower effort answers sooner.
            OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
            Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
            Fallbacks = new Default(),
            Messages =
            [
                new BetaUserMessageParam
                {
                    Content = new List<BetaContentBlockParam>
                    {
                        new BetaImageBlockParam
                        {
                            Source = new BetaBase64ImageSource
                            {
                                Data = Convert.ToBase64String(request.EncodedImage.Span),
                                MediaType = MediaType.ImagePng
                            }
                        },
                        new BetaTextBlockParam { Text = contextualPrompt }
                    }
                }
            ]
        };
    }

    /// <summary>
    /// Turns the accumulated stream into a result. Separated so stop reasons and empty
    /// responses can be tested without a transport.
    /// </summary>
    internal static VisionResult BuildResult(
        string responseText,
        string? stopReason,
        string model,
        long? inputTokens,
        long? outputTokens,
        int imageWidth,
        int imageHeight)
    {
        if (stopReason == "refusal")
        {
            throw new InvalidOperationException(
                "Claude declined to answer this request (stop reason: refusal).");
        }

        if (string.IsNullOrWhiteSpace(responseText))
        {
            throw new InvalidOperationException(
                $"Claude returned no response text (stop reason: {stopReason ?? "none reported"}).");
        }

        VisionTargetPayload? payload = VisionTargetParser.TryParse(responseText, imageWidth, imageHeight);

        int? input = ToInt(inputTokens);
        int? output = ToInt(outputTokens);
        VisionUsage? usage = input is null && output is null
            ? null
            : new VisionUsage(input + output, input, output);

        return new VisionResult(
            payload?.Answer ?? responseText.Trim(),
            model,
            usage,
            Targets: payload?.Targets,
            Status: payload?.Status,
            Action: payload?.Action);
    }

    /// <summary>
    /// Rate-limited, overloaded or failing on Anthropic's side: another provider may answer.
    /// </summary>
    internal static bool IsTransient(AnthropicApiException exception) =>
        exception is AnthropicRateLimitException
            or AnthropicOverloadedException
            or AnthropicServiceUnavailableException
            or AnthropicGatewayTimeoutException
            or Anthropic5xxException;

    internal static string DescribeApiError(AnthropicApiException exception, string? apiKey)
    {
        // The SDK raises one exception type per failure (AnthropicUnauthorizedException,
        // AnthropicRateLimitException, ...), so the type name is the status in words.
        string kind = exception.GetType().Name;
        string message = exception.Message;
        if (!string.IsNullOrEmpty(apiKey))
        {
            message = message.Replace(apiKey, "[redacted]", StringComparison.Ordinal);
        }

        return $"The Anthropic API returned an error ({kind}): {message}";
    }

    internal static string ResolveModel()
    {
        string? configured = AppConfiguration.Resolve(
            ModelEnvironmentVariable,
            static settings => settings.ClaudeModel);
        return string.IsNullOrWhiteSpace(configured) ? DefaultModel : configured.Trim();
    }

    private static int? ToInt(long? value) =>
        value is null ? null : (int)Math.Min(value.Value, int.MaxValue);

    private AnthropicClient GetClient()
    {
        // Locked for the same reason as the OpenAI provider: a hotkey and a tray click can
        // both arrive here at once.
        lock (_clientGate)
        {
            string? apiKey = _fixedApiKey ?? AppConfiguration.Resolve(
                ApiKeyEnvironmentVariable,
                static settings => settings.AnthropicApiKey);

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new InvalidOperationException(
                    "No Anthropic API key is configured. Open Gander AI settings to paste one, or "
                    + $"set {ApiKeyEnvironmentVariable} before starting.");
            }

            // Rebuilt when the key changes, so a key corrected in settings applies to the next
            // request rather than after a restart.
            if (_client is not null && _clientApiKey == apiKey)
            {
                return _client;
            }

            HttpClient httpClient = _httpClient ?? (_ownedHttpClient ??= new HttpClient
            {
                Timeout = RequestTimeout
            });

            _client = new AnthropicClient
            {
                ApiKey = apiKey,
                HttpClient = httpClient,
                MaxRetries = _maxRetries
            };
            _clientApiKey = apiKey;
            return _client;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _ownedHttpClient?.Dispose();
    }
}
