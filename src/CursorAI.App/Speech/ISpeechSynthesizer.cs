namespace CursorAI.App.Speech;

/// <summary>
/// Speaks text aloud. Local-only, for the same reasons as <see cref="ISpeechRecognizer"/>.
/// </summary>
public interface ISpeechSynthesizer : IDisposable
{
    string Description { get; }

    /// <summary>Speaks <paramref name="text"/>, completing when playback finishes.</summary>
    Task SpeakAsync(string text, CancellationToken cancellationToken);

    /// <summary>
    /// Speaks utterances in order as they arrive, completing when the last has been played.
    /// Default: one after another. Engines that can overlap synthesis with playback override it.
    /// </summary>
    async Task SpeakStreamAsync(IAsyncEnumerable<string> utterances, CancellationToken cancellationToken)
    {
        await foreach (string utterance in utterances.WithCancellation(cancellationToken))
        {
            await SpeakAsync(utterance, cancellationToken);
        }
    }

    /// <summary>Stops playback immediately. Safe to call when nothing is speaking.</summary>
    void Cancel();

    /// <summary>
    /// Loads whatever the first utterance would otherwise wait for, on a background thread.
    /// Default: nothing to load.
    /// </summary>
    void WarmUp()
    {
    }
}
