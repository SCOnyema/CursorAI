using CursorAI.App.Diagnostics;

namespace CursorAI.App.Vision;

/// <summary>
/// Tries the chosen provider first and, only if it is temporarily unavailable, the backup
/// providers the user listed, in order.
/// </summary>
/// <remarks>
/// Opt-in: with no backups configured this is never constructed. Only
/// <see cref="VisionProviderUnavailableException"/> moves a request on; every other failure
/// is returned as it is. The result names the provider that answered and why the earlier ones
/// did not, so a screen sent to a backup vendor is never sent silently.
/// </remarks>
internal sealed class FallbackVisionProvider : IVisionProvider
{
    private readonly IReadOnlyList<(string Name, IVisionProvider Provider)> _chain;

    internal FallbackVisionProvider(IReadOnlyList<(string Name, IVisionProvider Provider)> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (chain.Count == 0)
        {
            throw new ArgumentException("At least one provider is required.", nameof(chain));
        }

        _chain = chain;
    }

    public string Description =>
        $"{_chain[0].Provider.Description}, backed up by {string.Join(", then ", _chain.Skip(1).Select(c => c.Name))}";

    /// <summary>Warms only the chosen provider; backups are the rare path.</summary>
    public void WarmUp() => _chain[0].Provider.WarmUp();

    public async Task<VisionResult> AnalyzeAsync(
        VisionRequest request,
        CancellationToken cancellationToken)
    {
        List<string> skipped = [];
        VisionProviderUnavailableException? last = null;

        foreach ((string name, IVisionProvider provider) in _chain)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VisionResult result = await provider.AnalyzeAsync(request, cancellationToken);
                if (skipped.Count == 0)
                {
                    return result with { AnsweredBy = name };
                }

                TurnTimeline.Current?.Set("fallback_from", string.Join(",", skipped));
                return result with
                {
                    AnsweredBy = name,
                    FallbackNote = $"{string.Join(" and ", skipped)} unavailable"
                };
            }
            catch (VisionProviderUnavailableException exception)
            {
                Console.Error.WriteLine($"{name} unavailable, trying the next provider: {exception.Message}");
                skipped.Add(name);
                last = exception;
            }
        }

        throw new VisionProviderUnavailableException(
            $"Every configured provider was unavailable ({string.Join(", ", skipped)}). "
            + $"Last error: {last!.Message}",
            last);
    }

    public void Dispose()
    {
        foreach ((_, IVisionProvider provider) in _chain)
        {
            provider.Dispose();
        }
    }
}
