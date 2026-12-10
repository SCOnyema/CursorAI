using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace GanderAI.App.Diagnostics;

/// <summary>
/// Points in one turn that are timed. Order matches the pipeline, not importance.
/// </summary>
internal enum TurnStage
{
    /// <summary>Hotkey or tray action that started the turn.</summary>
    Triggered,

    /// <summary>Push-to-talk key seen released (polled every ~30 ms, so up to that late).</summary>
    KeyReleased,

    /// <summary>Microphone stopped and the recorded buffer is in hand.</summary>
    AudioReady,

    TranscriptReady,
    CaptureDone,
    ImageEncoded,

    /// <summary>First attempt handed to the HTTP stack. Later attempts do not move it.</summary>
    FirstRequestSent,

    /// <summary>The attempt that produced the final response.</summary>
    RequestSent,

    ResponseHeaders,
    FirstByte,
    LastByte,

    /// <summary>The provider call has returned a parsed result to the UI.</summary>
    ResponseParsed,

    /// <summary>Answer shown and any overlay drawn, immediately before speech is requested.</summary>
    GuidanceShown,

    /// <summary>Text written to Piper's stdin.</summary>
    SpeakRequested,

    /// <summary>First PCM chunk from Piper placed in the playing output buffer.</summary>
    FirstAudio,
}

/// <summary>
/// Timestamps for one turn, written as a single JSON line when the turn ends.
/// </summary>
/// <remarks>
/// Carried in an <see cref="AsyncLocal{T}"/> so the recogniser, providers and synthesiser can
/// mark their own stages without a timing parameter on every interface. A component that
/// starts long-lived background work (Piper's audio pump) must not read
/// <see cref="Current"/> from that work, because it would keep the first turn's timeline.
///
/// Records numbers, model names and an outcome only: never the question, the answer, audio,
/// screen content, window titles or credentials.
/// </remarks>
internal sealed class TurnTimeline
{
    private static readonly AsyncLocal<TurnTimeline?> CurrentTimeline = new();
    private static readonly int StageCount = Enum.GetValues<TurnStage>().Length;

    private readonly long[] _marks = new long[StageCount];
    private readonly Dictionary<string, object?> _facts = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly double _ticksPerMillisecond;
    private int _completed;

    internal TurnTimeline(string kind, DateTimeOffset startedAt, long triggeredAt, long ticksPerSecond)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        Kind = kind;
        StartedAt = startedAt;
        _ticksPerMillisecond = ticksPerSecond / 1000.0;
        _marks[(int)TurnStage.Triggered] = triggeredAt;
    }

    /// <summary>The timeline of the turn running on this async flow, if any.</summary>
    internal static TurnTimeline? Current => CurrentTimeline.Value;

    internal string Kind { get; }

    internal DateTimeOffset StartedAt { get; }

    /// <summary>Starts timing a turn and makes it <see cref="Current"/> for this async flow.</summary>
    internal static TurnTimeline Begin(string kind)
    {
        TurnTimeline timeline = new(kind, DateTimeOffset.Now, Stopwatch.GetTimestamp(), Stopwatch.Frequency);
        CurrentTimeline.Value = timeline;
        return timeline;
    }

    /// <summary>Records a stage now. The first mark wins; later ones are ignored.</summary>
    internal void Mark(TurnStage stage) => MarkAt(stage, Stopwatch.GetTimestamp());

    internal void MarkAt(TurnStage stage, long timestamp)
    {
        Interlocked.CompareExchange(ref _marks[(int)stage], timestamp, 0);
    }

    /// <summary>Records a stage now, replacing any earlier mark. For per-attempt stages.</summary>
    internal void MarkLatest(TurnStage stage) => MarkLatestAt(stage, Stopwatch.GetTimestamp());

    internal void MarkLatestAt(TurnStage stage, long timestamp)
    {
        Volatile.Write(ref _marks[(int)stage], timestamp);
    }

    /// <summary>Attaches a non-sensitive fact (a count, a flag, a model name).</summary>
    internal void Set(string key, object? value)
    {
        lock (_gate)
        {
            _facts[key] = value;
        }
    }

    /// <summary>Milliseconds between two stages, or null when either was not reached.</summary>
    internal double? Between(TurnStage from, TurnStage to)
    {
        long start = Volatile.Read(ref _marks[(int)from]);
        long end = Volatile.Read(ref _marks[(int)to]);
        return start == 0 || end == 0 ? null : Math.Round((end - start) / _ticksPerMillisecond, 1);
    }

    /// <summary>
    /// The turn as one JSON object. Stage durations are named for the brief's table; every
    /// reached mark is also listed as an offset from the trigger so gaps can be rebuilt.
    /// </summary>
    internal string ToJson(string outcome)
    {
        TurnStage origin = Volatile.Read(ref _marks[(int)TurnStage.KeyReleased]) != 0
            ? TurnStage.KeyReleased
            : TurnStage.Triggered;

        Dictionary<string, object?> stages = new(StringComparer.Ordinal)
        {
            ["release_to_transcript"] = Between(TurnStage.KeyReleased, TurnStage.TranscriptReady),
            ["release_to_audio_ready"] = Between(TurnStage.KeyReleased, TurnStage.AudioReady),
            ["whisper"] = Between(TurnStage.AudioReady, TurnStage.TranscriptReady),
            ["transcript_to_capture"] = Between(TurnStage.TranscriptReady, TurnStage.CaptureDone),
            ["capture_to_request"] = Between(TurnStage.CaptureDone, TurnStage.FirstRequestSent),
            ["png_encode"] = Between(TurnStage.CaptureDone, TurnStage.ImageEncoded),
            ["retry_overhead"] = Between(TurnStage.FirstRequestSent, TurnStage.RequestSent),
            ["request_to_headers"] = Between(TurnStage.RequestSent, TurnStage.ResponseHeaders),
            ["request_to_first_byte"] = Between(TurnStage.RequestSent, TurnStage.FirstByte),
            ["first_to_last_byte"] = Between(TurnStage.FirstByte, TurnStage.LastByte),
            ["request_to_last_byte"] = Between(TurnStage.RequestSent, TurnStage.LastByte),
            ["last_byte_to_first_audio"] = Between(TurnStage.LastByte, TurnStage.FirstAudio),
            ["last_byte_to_parsed"] = Between(TurnStage.LastByte, TurnStage.ResponseParsed),
            ["parsed_to_guidance_shown"] = Between(TurnStage.ResponseParsed, TurnStage.GuidanceShown),
            ["guidance_to_speak_requested"] = Between(TurnStage.GuidanceShown, TurnStage.SpeakRequested),
            ["speak_requested_to_first_audio"] = Between(TurnStage.SpeakRequested, TurnStage.FirstAudio),
            ["headline_to_first_audio"] = Between(origin, TurnStage.FirstAudio),
        };

        Dictionary<string, double> marks = new(StringComparer.Ordinal);
        foreach (TurnStage stage in Enum.GetValues<TurnStage>())
        {
            if (Between(TurnStage.Triggered, stage) is { } offset)
            {
                marks[ToSnakeCase(stage.ToString())] = offset;
            }
        }

        Dictionary<string, object?> facts;
        lock (_gate)
        {
            facts = new Dictionary<string, object?>(_facts, StringComparer.Ordinal);
        }

        Dictionary<string, object?> line = new(StringComparer.Ordinal)
        {
            ["started"] = StartedAt.ToString("O"),
            ["kind"] = Kind,
            ["outcome"] = outcome,
            ["headline_from"] = origin == TurnStage.KeyReleased ? "key_release" : "trigger",
            ["stages_ms"] = stages,
            ["marks_ms"] = marks,
            ["facts"] = facts,
        };

        return JsonSerializer.Serialize(line);
    }

    /// <summary>
    /// Writes the turn to the timing log and a one-line summary to the console log. Only the
    /// first call does anything, so every exit path can call it safely.
    /// </summary>
    internal void Complete(string outcome)
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
        {
            return;
        }

        string json = ToJson(outcome);
        TurnTimingLog.Append(json);

        TurnStage origin = Volatile.Read(ref _marks[(int)TurnStage.KeyReleased]) != 0
            ? TurnStage.KeyReleased
            : TurnStage.Triggered;
        string headline = Between(origin, TurnStage.FirstAudio) is { } ms ? $"{ms:F0} ms" : "n/a";
        Console.WriteLine($"Turn timing ({Kind}, {outcome}): to first audio {headline}.");
    }

    private static string ToSnakeCase(string name)
    {
        StringBuilder builder = new(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsUpper(c) && i > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }
}

/// <summary>
/// Appends turn timings to %LOCALAPPDATA%\GanderAI\logs\turns-yyyyMMdd.jsonl, one object per
/// line, kept apart from the main log so it can be analysed without parsing free text.
/// </summary>
internal static class TurnTimingLog
{
    private static readonly object Gate = new();

    internal static string PathFor(DateTime day) =>
        Path.Combine(FileLog.LogDirectory, $"turns-{day:yyyyMMdd}.jsonl");

    internal static void Append(string jsonLine)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(FileLog.LogDirectory);
                File.AppendAllText(
                    PathFor(DateTime.Now),
                    jsonLine + "\n",
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Losing a timing line must never affect the turn itself.
            Debug.WriteLine($"Could not write turn timing: {exception.Message}");
        }
    }
}
