using System.IO;
using System.Net.Http;
using System.Text;

namespace GanderAI.App.Diagnostics;

/// <summary>
/// Reads a response body while marking when its first and last bytes arrived.
/// </summary>
/// <remarks>
/// Response headers alone are not "first byte": a server can send headers early and the body
/// late, so the body stream is read by hand. Each attempt overwrites the marks, leaving the
/// attempt whose response was actually used.
/// </remarks>
internal static class TimedHttpBody
{
    internal static async Task<string> ReadAsStringAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        TurnTimeline? timeline = TurnTimeline.Current;

        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[16 * 1024];
        bool sawFirst = false;
        int read;

        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (!sawFirst)
            {
                timeline?.MarkLatest(TurnStage.FirstByte);
                sawFirst = true;
            }

            buffer.Write(chunk, 0, read);
        }

        timeline?.MarkLatest(TurnStage.LastByte);
        timeline?.Set("response_bytes", buffer.Length);

        Encoding encoding = ResolveEncoding(content.Headers.ContentType?.CharSet);
        string text = encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);

        // HttpContent.ReadAsStringAsync drops a byte-order mark; keep that behaviour.
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
    }

    private static Encoding ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(charset.Trim('"'));
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}
