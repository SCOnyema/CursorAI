namespace GanderAI.App.Vision;

/// <summary>
/// The reply format for guidance requests: the spoken answer as plain text first, then a
/// marker line, then the located elements as JSON. Answer-first is what lets the answer be
/// spoken while it is still arriving; the marker is what keeps the coordinates from ever being
/// spoken or shown.
/// </summary>
internal static class GuidanceBlock
{
    internal const string Marker = "<<<TARGETS>>>";
}

/// <summary>
/// Watches a reply as it streams in and passes on only the text meant for the user: everything
/// before the guidance marker. Text that might be the start of the marker is held back until
/// it is known not to be.
/// </summary>
/// <remarks>
/// A reply that opens with "{" is the older all-JSON format, which cannot be spoken until it is
/// complete; nothing is passed on for it and the caller speaks the parsed answer at the end.
/// </remarks>
internal sealed class SpeakableTextFilter
{
    private readonly System.Text.StringBuilder _pending = new();
    private bool _decided;
    private bool _suppressed;
    private bool _markerSeen;

    /// <summary>True once any text has been passed on.</summary>
    internal bool HasEmitted { get; private set; }

    /// <summary>Feeds one streamed fragment; returns the newly visible text, possibly empty.</summary>
    internal string Append(string delta)
    {
        if (_markerSeen || _suppressed || string.IsNullOrEmpty(delta))
        {
            return string.Empty;
        }

        _pending.Append(delta);
        string pending = _pending.ToString();

        if (!_decided)
        {
            string start = pending.TrimStart();
            if (start.Length == 0)
            {
                return string.Empty;
            }

            _decided = true;
            if (start[0] == '{')
            {
                _suppressed = true;
                _pending.Clear();
                return string.Empty;
            }
        }

        int marker = pending.IndexOf(GuidanceBlock.Marker, StringComparison.Ordinal);
        if (marker >= 0)
        {
            _markerSeen = true;
            _pending.Clear();
            return Emit(pending[..marker]);
        }

        // Hold back the longest tail that could still grow into the marker.
        int hold = 0;
        for (int length = Math.Min(GuidanceBlock.Marker.Length - 1, pending.Length); length > 0; length--)
        {
            if (GuidanceBlock.Marker.StartsWith(pending[^length..], StringComparison.Ordinal))
            {
                hold = length;
                break;
            }
        }

        string visible = pending[..^hold];
        _pending.Clear().Append(pending[^hold..]);
        return Emit(visible);
    }

    /// <summary>At the end of the stream: whatever was held back, if no marker ever came.</summary>
    internal string Flush()
    {
        if (_markerSeen || _suppressed)
        {
            return string.Empty;
        }

        string rest = _pending.ToString();
        _pending.Clear();
        return Emit(rest);
    }

    private string Emit(string text)
    {
        if (text.Length > 0)
        {
            HasEmitted = true;
        }

        return text;
    }
}
