using System.Threading.Channels;

namespace GanderAI.App.Speech;

/// <summary>
/// Speaks an answer sentence by sentence while it is still arriving: text goes in as it
/// streams, complete sentences go to the synthesiser in order, one utterance queue per answer.
/// </summary>
/// <remarks>
/// The spoken total is capped like <see cref="SpokenResponseFormatter"/> caps a whole answer,
/// so a long reply is not read out in full. Text is never re-spoken: once a sentence is queued
/// it is the synthesiser's, and a failure later in the stream stops speech rather than
/// replaying anything.
/// </remarks>
internal sealed class StreamingSpeech
{
    private readonly object _gate = new();
    private readonly SentenceChunker _chunker = new();
    private readonly Channel<string> _sentences = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop;
    private readonly ISpeechSynthesizer _synthesizer;
    private readonly Action? _onFirstSentence;
    private readonly int _maximumCharacters;

    private int _queuedCharacters;
    private bool _capReached;
    private bool _completed;

    internal StreamingSpeech(
        ISpeechSynthesizer synthesizer,
        CancellationToken cancellationToken,
        Action? onFirstSentence = null,
        int maximumCharacters = SpokenResponseFormatter.DefaultMaximumCharacters)
    {
        _synthesizer = synthesizer ?? throw new ArgumentNullException(nameof(synthesizer));
        _onFirstSentence = onFirstSentence;
        _maximumCharacters = maximumCharacters;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Completion = _synthesizer.SpeakStreamAsync(_sentences.Reader.ReadAllAsync(_stop.Token), _stop.Token);
    }

    /// <summary>Finishes when everything queued has been spoken, or speech was stopped.</summary>
    internal Task Completion { get; }

    /// <summary>True once at least one sentence has been queued.</summary>
    internal bool HasSpoken => Volatile.Read(ref _queuedCharacters) > 0;

    /// <summary>Feeds streamed answer text.</summary>
    internal void Add(string text)
    {
        List<string> ready;
        lock (_gate)
        {
            if (_completed || _capReached)
            {
                return;
            }

            ready = [.. _chunker.Append(text)];
        }

        Queue(ready);
    }

    /// <summary>No more text: speaks what is left and lets <see cref="Completion"/> finish.</summary>
    internal void Complete()
    {
        string rest;
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            rest = _capReached ? string.Empty : _chunker.Flush();
        }

        if (rest.Length > 0)
        {
            Queue([rest]);
        }

        lock (_gate)
        {
            _completed = true;
        }

        _sentences.Writer.TryComplete();
    }

    /// <summary>
    /// Stops speaking now and discards anything not yet spoken. Used when the answer fails
    /// part-way: what was said stays said, and nothing is repeated.
    /// </summary>
    internal async Task StopAsync()
    {
        lock (_gate)
        {
            _completed = true;
        }

        _sentences.Writer.TryComplete();
        _stop.Cancel();

        try
        {
            await Completion;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Queue(IReadOnlyList<string> sentences)
    {
        foreach (string raw in sentences)
        {
            string spoken = SpokenResponseFormatter.Format(raw, int.MaxValue);
            if (spoken.Length == 0)
            {
                continue;
            }

            bool first;
            lock (_gate)
            {
                if (_capReached)
                {
                    return;
                }

                int remaining = _maximumCharacters - _queuedCharacters;
                if (spoken.Length > remaining)
                {
                    _capReached = true;
                    if (_queuedCharacters > 0)
                    {
                        return;
                    }

                    // A first sentence longer than the cap is cut, as the formatter would.
                    spoken = SpokenResponseFormatter.Format(spoken, _maximumCharacters);
                }

                first = _queuedCharacters == 0;
                _queuedCharacters += spoken.Length;
            }

            _sentences.Writer.TryWrite(spoken);
            if (first)
            {
                _onFirstSentence?.Invoke();
            }
        }
    }
}
