namespace GanderAI.App.Vision;

/// <summary>
/// The provider could not answer for a reason another provider would not share: it was
/// rate-limited, overloaded, returned a server error, timed out, or could not be reached -
/// after its own retries were spent.
/// </summary>
/// <remarks>
/// This is the only failure that may move a request to a backup provider. A bad key, a bad
/// request, a refusal or an unparseable answer stays an ordinary
/// <see cref="InvalidOperationException"/>, because sending the same screen to another vendor
/// would not fix it and would put it somewhere the user did not need it to go.
///
/// Derived from <see cref="InvalidOperationException"/> so every existing failure path keeps
/// handling it exactly as before.
/// </remarks>
public sealed class VisionProviderUnavailableException : InvalidOperationException
{
    public VisionProviderUnavailableException(string message)
        : base(message)
    {
    }

    public VisionProviderUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
