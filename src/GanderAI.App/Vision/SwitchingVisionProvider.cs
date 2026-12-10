namespace GanderAI.App.Vision;

/// <summary>
/// Holds the active provider and replaces it when the configured provider changes, so picking
/// a different provider in settings applies without restarting Gander AI.
/// </summary>
/// <remarks>
/// This is selection, not fallback: the provider used is always the one configured, a name
/// that cannot be built is an error for that request, and the previous provider is never used
/// in its place.
///
/// A provider that has been replaced is disposed only once no request is still using it, so a
/// change saved while a question is in flight cannot pull the transport out from under it.
/// </remarks>
internal sealed class SwitchingVisionProvider : IVisionProvider
{
    private readonly object _gate = new();
    private readonly Func<string?> _resolveName;
    private readonly Func<string?, IVisionProvider> _create;
    private readonly Dictionary<IVisionProvider, int> _inFlight = [];
    private readonly HashSet<IVisionProvider> _retired = [];

    private string _currentName;
    private IVisionProvider _current;
    private bool _isDisposed;

    /// <summary>
    /// Builds the configured provider immediately, so a misconfiguration still stops startup
    /// rather than surfacing on the first question.
    /// </summary>
    internal SwitchingVisionProvider(
        Func<string?> resolveName,
        Func<string?, IVisionProvider> create)
    {
        _resolveName = resolveName ?? throw new ArgumentNullException(nameof(resolveName));
        _create = create ?? throw new ArgumentNullException(nameof(create));

        _currentName = VisionProviderFactory.Normalize(_resolveName());
        _current = _create(_currentName);
    }

    public string Description
    {
        get
        {
            lock (_gate)
            {
                return _current.Description;
            }
        }
    }

    /// <summary>The normalised name of the provider currently in use.</summary>
    internal string CurrentName
    {
        get
        {
            lock (_gate)
            {
                return _currentName;
            }
        }
    }

    /// <summary>
    /// Applies the configured provider now. Called after settings are saved, so the panel
    /// names the right vendor before the next question and a bad choice is reported at once.
    /// </summary>
    /// <returns>True when the provider changed.</returns>
    internal bool Refresh()
    {
        lock (_gate)
        {
            return SwitchIfConfiguredChanged();
        }
    }

    public void WarmUp()
    {
        IVisionProvider current;
        lock (_gate)
        {
            current = _current;
        }

        current.WarmUp();
    }

    public Task<VisionResult> AnalyzeAsync(
        VisionRequest request,
        CancellationToken cancellationToken) => AnalyzeAsync(request, null, cancellationToken);

    public async Task<VisionResult> AnalyzeAsync(
        VisionRequest request,
        Action<string>? onTextDelta,
        CancellationToken cancellationToken)
    {
        IVisionProvider provider = Acquire();
        try
        {
            return await provider.AnalyzeAsync(request, onTextDelta, cancellationToken);
        }
        finally
        {
            Release(provider);
        }
    }

    private IVisionProvider Acquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            SwitchIfConfiguredChanged();
            _inFlight[_current] = _inFlight.GetValueOrDefault(_current) + 1;
            return _current;
        }
    }

    private void Release(IVisionProvider provider)
    {
        IVisionProvider? toDispose = null;
        lock (_gate)
        {
            int remaining = _inFlight[provider] - 1;
            if (remaining > 0)
            {
                _inFlight[provider] = remaining;
                return;
            }

            _inFlight.Remove(provider);
            if (_retired.Remove(provider))
            {
                toDispose = provider;
            }
        }

        toDispose?.Dispose();
    }

    /// <summary>Caller holds <see cref="_gate"/>.</summary>
    private bool SwitchIfConfiguredChanged()
    {
        string configured = VisionProviderFactory.Normalize(_resolveName());
        if (configured == _currentName)
        {
            return false;
        }

        // Built before anything changes: if it throws, the request fails with the reason and
        // the current provider stays as it is rather than being swapped for something unknown.
        IVisionProvider next = _create(configured);
        IVisionProvider previous = _current;
        _current = next;
        _currentName = configured;

        if (_inFlight.ContainsKey(previous))
        {
            _retired.Add(previous);
        }
        else
        {
            previous.Dispose();
        }

        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _current.Dispose();
            foreach (IVisionProvider retired in _retired)
            {
                retired.Dispose();
            }

            _retired.Clear();
        }
    }
}
