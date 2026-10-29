using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CursorAI.App.Diagnostics;

namespace CursorAI.Tests;

public sealed class TurnTimelineTests
{
    // One tick per microsecond keeps the arithmetic readable: 1000 ticks = 1 ms.
    private const long TicksPerSecond = 1_000_000;

    private static TurnTimeline Create() =>
        new("voice", DateTimeOffset.Parse("2026-10-29T10:00:00Z"), triggeredAt: 1_000, TicksPerSecond);

    private static JsonElement Stages(TurnTimeline timeline, string outcome = "completed")
    {
        using JsonDocument document = JsonDocument.Parse(timeline.ToJson(outcome));
        return document.RootElement.GetProperty("stages_ms").Clone();
    }

    [Fact]
    public void StagesAreMillisecondsBetweenMarks()
    {
        TurnTimeline timeline = Create();
        timeline.MarkAt(TurnStage.KeyReleased, 2_000_000);
        timeline.MarkAt(TurnStage.AudioReady, 2_050_000);
        timeline.MarkAt(TurnStage.TranscriptReady, 2_850_000);
        timeline.MarkAt(TurnStage.CaptureDone, 2_860_000);
        timeline.MarkAt(TurnStage.FirstRequestSent, 3_000_000);
        timeline.MarkAt(TurnStage.RequestSent, 3_000_000);
        timeline.MarkAt(TurnStage.FirstByte, 9_000_000);
        timeline.MarkAt(TurnStage.LastByte, 9_100_000);
        timeline.MarkAt(TurnStage.FirstAudio, 9_600_000);

        JsonElement stages = Stages(timeline);

        Assert.Equal(850, stages.GetProperty("release_to_transcript").GetDouble());
        Assert.Equal(800, stages.GetProperty("whisper").GetDouble());
        Assert.Equal(140, stages.GetProperty("capture_to_request").GetDouble());
        Assert.Equal(6000, stages.GetProperty("request_to_first_byte").GetDouble());
        Assert.Equal(100, stages.GetProperty("first_to_last_byte").GetDouble());
        Assert.Equal(500, stages.GetProperty("last_byte_to_first_audio").GetDouble());
        Assert.Equal(7600, stages.GetProperty("headline_to_first_audio").GetDouble());
    }

    [Fact]
    public void UnreachedStagesAreNullNotZero()
    {
        TurnTimeline timeline = Create();
        timeline.MarkAt(TurnStage.RequestSent, 5_000);
        timeline.MarkAt(TurnStage.LastByte, 9_000);

        JsonElement stages = Stages(timeline, "failed");

        // An SDK path that cannot see the first byte must not report one.
        Assert.Equal(JsonValueKind.Null, stages.GetProperty("request_to_first_byte").ValueKind);
        Assert.Equal(4, stages.GetProperty("request_to_last_byte").GetDouble());
        Assert.Equal(JsonValueKind.Null, stages.GetProperty("headline_to_first_audio").ValueKind);
    }

    [Fact]
    public void MarkKeepsTheFirstValueAndMarkLatestReplacesIt()
    {
        TurnTimeline timeline = Create();
        timeline.MarkAt(TurnStage.FirstRequestSent, 2_000);
        timeline.MarkAt(TurnStage.FirstRequestSent, 5_000);
        timeline.MarkLatestAt(TurnStage.RequestSent, 2_000);
        timeline.MarkLatestAt(TurnStage.RequestSent, 5_000);

        Assert.Equal(1, timeline.Between(TurnStage.Triggered, TurnStage.FirstRequestSent));
        Assert.Equal(4, timeline.Between(TurnStage.Triggered, TurnStage.RequestSent));
        Assert.Equal(3, Stages(timeline).GetProperty("retry_overhead").GetDouble());
    }

    [Fact]
    public void HeadlineFallsBackToTheTriggerWithoutAKeyRelease()
    {
        TurnTimeline timeline = new("typed", DateTimeOffset.Now, triggeredAt: 1_000, TicksPerSecond);
        timeline.MarkAt(TurnStage.FirstAudio, 11_000);

        using JsonDocument document = JsonDocument.Parse(timeline.ToJson("completed"));

        Assert.Equal("trigger", document.RootElement.GetProperty("headline_from").GetString());
        Assert.Equal(10, document.RootElement.GetProperty("stages_ms")
            .GetProperty("headline_to_first_audio").GetDouble());
    }

    [Fact]
    public void JsonCarriesOnlyTheExpectedTopLevelFields()
    {
        TurnTimeline timeline = Create();
        timeline.Set("model", "gemini-3.8-flash");
        timeline.Set("output_tokens", 120);

        using JsonDocument document = JsonDocument.Parse(timeline.ToJson("completed"));
        string[] names = document.RootElement.EnumerateObject().Select(p => p.Name).ToArray();

        Assert.Equal(
            ["started", "kind", "outcome", "headline_from", "stages_ms", "marks_ms", "facts"],
            names);
        Assert.Equal(120, document.RootElement.GetProperty("facts").GetProperty("output_tokens").GetInt32());
        Assert.True(document.RootElement.GetProperty("marks_ms").TryGetProperty("triggered", out _));
    }

    [Fact]
    public async Task TimedBodyMarksFirstAndLastByteAndDecodesUtf8()
    {
        TurnTimeline timeline = TurnTimeline.Begin("test");
        byte[] body = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("{\"text\":\"café\"}")];
        using HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

        string text = await TimedHttpBody.ReadAsStringAsync(response.Content, CancellationToken.None);

        Assert.Equal("{\"text\":\"café\"}", text);
        Assert.NotNull(timeline.Between(TurnStage.Triggered, TurnStage.FirstByte));
        Assert.NotNull(timeline.Between(TurnStage.FirstByte, TurnStage.LastByte));
    }

    [Fact]
    public async Task TimedBodyWorksWithoutATurnInProgress()
    {
        using HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StringContent("ok") };

        // Run on a fresh flow so a timeline begun by another test cannot be current.
        Task<string> read;
        using (ExecutionContext.SuppressFlow())
        {
            read = Task.Run(() => TimedHttpBody.ReadAsStringAsync(response.Content, CancellationToken.None));
        }

        string text = await read;

        Assert.Equal("ok", text);
    }
}
