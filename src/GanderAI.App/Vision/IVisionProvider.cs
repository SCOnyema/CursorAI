namespace GanderAI.App.Vision;

/// <summary>
/// Provider-neutral vision boundary. Implementations own their own transport or SDK types,
/// model identifier, credential lookup, request translation, and response extraction.
/// Nothing above this interface may reference a vendor type.
/// </summary>
/// <remarks>
/// Disposal is part of the contract so a composition root can hold an
/// <see cref="IVisionProvider"/> rather than a concrete type purely to release a transport.
/// Implementations with nothing to release should implement it as a no-op.
/// </remarks>
public interface IVisionProvider : IDisposable
{
    /// <summary>Human-readable provider and model, for diagnostics and logging.</summary>
    string Description { get; }

    Task<VisionResult> AnalyzeAsync(VisionRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// As <see cref="AnalyzeAsync(VisionRequest, CancellationToken)"/>, also passing each piece
    /// of reply text to <paramref name="onTextDelta"/> as it arrives. The pieces are the raw
    /// reply, guidance block included; the final result is still the parsed answer.
    /// </summary>
    /// <remarks>
    /// Default: no streaming, so no pieces - callers must cope with receiving none and use the
    /// final result instead. Providers override this once streaming has been verified against
    /// a live endpoint.
    /// </remarks>
    Task<VisionResult> AnalyzeAsync(
        VisionRequest request,
        Action<string>? onTextDelta,
        CancellationToken cancellationToken) => AnalyzeAsync(request, cancellationToken);

    /// <summary>
    /// Pays one-off local setup costs (loading an SDK, building a client) ahead of the first
    /// question, on a background thread. Must not touch the network: nothing leaves the
    /// machine until the user asks. Default: nothing to warm.
    /// </summary>
    void WarmUp()
    {
    }
}
