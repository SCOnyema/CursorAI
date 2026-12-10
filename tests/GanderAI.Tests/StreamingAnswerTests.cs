using GanderAI.App.Speech;
using GanderAI.App.Vision;

namespace GanderAI.Tests;

public class SpeakableTextFilterTests
{
    private static string Feed(SpeakableTextFilter filter, params string[] deltas) =>
        string.Concat(deltas.Select(filter.Append)) + filter.Flush();

    [Fact]
    public void PassesProseThroughAndStopsAtTheMarker()
    {
        SpeakableTextFilter filter = new();

        string visible = Feed(filter, "Click Export. ", "Then PDF.\n<<<TARGETS>>>\n[{\"label\":\"Export\"}]");

        Assert.Equal("Click Export. Then PDF.\n", visible);
    }

    [Fact]
    public void NeverLeaksAMarkerSplitAcrossFragments()
    {
        SpeakableTextFilter filter = new();

        string visible = Feed(filter, "Done.\n<<<TAR", "GETS>>>[{\"box_2d\":[1,2,3,4]}]");

        Assert.Equal("Done.\n", visible);
        Assert.DoesNotContain("<", visible);
        Assert.DoesNotContain("box_2d", visible);
    }

    [Fact]
    public void ReleasesHeldTextOnceItCannotBeTheMarker()
    {
        SpeakableTextFilter filter = new();

        Assert.Equal("Use ", filter.Append("Use <<"));
        Assert.Equal("<<b> tags.", filter.Append("b> tags."));
    }

    [Fact]
    public void WithoutAMarker_FlushReturnsTheHeldTail()
    {
        SpeakableTextFilter filter = new();

        Assert.Equal("All done <", Feed(filter, "All done <"));
    }

    [Fact]
    public void TheOlderAllJsonReply_IsNeverPassedOn()
    {
        // It cannot be spoken until complete, so the caller speaks the parsed answer instead.
        SpeakableTextFilter filter = new();

        string visible = Feed(filter, "  {\"answer\":\"Hi\",", "\"targets\":[]}");

        Assert.Equal(string.Empty, visible);
        Assert.False(filter.HasEmitted);
    }
}

public class GuidanceBlockParserTests
{
    [Fact]
    public void AnswerFirstReply_YieldsTheAnswerAndTargets()
    {
        const string reply = "Click Export PDF.\n<<<TARGETS>>>\n[{\"label\":\"Export PDF\",\"box_2d\":[369,155,429,262]}]";

        VisionTargetPayload payload = VisionTargetParser.TryParse(reply, 1920, 1080)!;

        Assert.Equal("Click Export PDF.", payload.Answer);
        VisionTarget target = Assert.Single(payload.Targets);
        Assert.Equal("Export PDF", target.Label);
    }

    [Fact]
    public void AMalformedBlock_KeepsTheAnswerAndDropsOnlyTheHighlight()
    {
        const string reply = "Click Export PDF.\n<<<TARGETS>>>\n[{\"label\":\"Export PDF\",\"box_2d\":[369,";

        VisionTargetPayload payload = VisionTargetParser.TryParse(reply, 1920, 1080)!;

        Assert.Equal("Click Export PDF.", payload.Answer);
        Assert.Empty(payload.Targets);
    }

    [Fact]
    public void AnEmptyBlock_MeansNoTargets()
    {
        VisionTargetPayload payload = VisionTargetParser.TryParse("It is a chart.\n<<<TARGETS>>>\n[]", 100, 100)!;

        Assert.Equal("It is a chart.", payload.Answer);
        Assert.Empty(payload.Targets);
    }

    [Fact]
    public void AFencedBlockOrAnObjectWrapper_IsTolerated()
    {
        const string reply = "Here.\n<<<TARGETS>>>\n```json\n{\"targets\":[{\"label\":\"OK\",\"box_2d\":[0,0,500,500]}]}\n```";

        VisionTargetPayload payload = VisionTargetParser.TryParse(reply, 100, 100)!;

        Assert.Equal("Here.", payload.Answer);
        Assert.Single(payload.Targets);
    }

    [Fact]
    public void AReplyWithNoBlock_IsPlainProse()
    {
        Assert.Null(VisionTargetParser.TryParse("Just an answer.", 100, 100));
    }

    [Fact]
    public void ThePromptAsksForTheAnswerBeforeTheMarker()
    {
        string prompt = VisionPromptBuilder.Build(TestRequests.WithTargets());

        Assert.Contains(GuidanceBlock.Marker, prompt);
        Assert.Contains("Write your answer first", prompt);
        Assert.DoesNotContain("Reply with ONLY a JSON object", prompt);
    }
}

public class SentenceChunkerTests
{
    private static List<string> Chunk(params string[] deltas)
    {
        SentenceChunker chunker = new();
        List<string> sentences = [];
        foreach (string delta in deltas)
        {
            sentences.AddRange(chunker.Append(delta));
        }

        string rest = chunker.Flush();
        if (rest.Length > 0)
        {
            sentences.Add(rest);
        }

        return sentences;
    }

    [Fact]
    public void SplitsAtSentenceEndsAcrossFragments()
    {
        Assert.Equal(
            ["Open the File menu.", "Choose Export!", "Done?"],
            Chunk("Open the Fi", "le menu. Choose Ex", "port! Done?"));
    }

    [Fact]
    public void HoldsATerminatorAtTheEndUntilTheNextCharacterArrives()
    {
        SentenceChunker chunker = new();

        Assert.Empty(chunker.Append("Version 3."));
        Assert.Equal(["Version 3.5 is installed."], chunker.Append("5 is installed. "));
    }

    [Theory]
    [InlineData("It costs 3.50 dollars today.")]
    [InlineData("Install v1.0 of the tool.")]
    [InlineData("Open example.com/help for details.")]
    [InlineData(@"Run C:\tools\setup.exe as admin.")]
    [InlineData("Use a shortcut, e.g. Ctrl+S, to save.")]
    [InlineData("Ask Dr. Smith about it.")]
    [InlineData("Compare this vs. that one.")]
    public void DoesNotSplitInsideNumbersNamesAddressesOrAbbreviations(string sentence)
    {
        Assert.Equal([sentence], Chunk(sentence + " "));
    }

    [Fact]
    public void TreatsLineBreaksAsBoundariesAndKeepsStepNumbersWithTheirStep()
    {
        Assert.Equal(
            ["To export:", "1. Open the File menu", "2. Click Export."],
            Chunk("To export:\n1. Open the File menu\n2. Click Export."));
    }

    [Fact]
    public void KeepsAClosingQuoteWithItsSentence()
    {
        Assert.Equal(["Click \"Save.\"", "Then close."], Chunk("Click \"Save.\" Then close."));
    }
}

public class StreamingSpeechTests
{
    [Fact]
    public async Task SpeaksCompleteSentencesInOrderAsTheyArrive()
    {
        RecordingSynthesizer synthesizer = new();
        StreamingSpeech speech = new(synthesizer, CancellationToken.None);

        speech.Add("First sentence. Sec");
        await synthesizer.WaitForAsync(1);
        Assert.Equal(["First sentence."], synthesizer.Spoken);

        speech.Add("ond sentence. Third");
        speech.Complete();
        await speech.Completion;

        Assert.Equal(["First sentence.", "Second sentence.", "Third"], synthesizer.Spoken);
    }

    [Fact]
    public async Task StripsMarkdownBeforeSpeaking()
    {
        RecordingSynthesizer synthesizer = new();
        StreamingSpeech speech = new(synthesizer, CancellationToken.None);

        speech.Add("Click **Export PDF** now. ");
        speech.Complete();
        await speech.Completion;

        Assert.Equal(["Click Export PDF now."], synthesizer.Spoken);
    }

    [Fact]
    public async Task StopsQueueingOnceTheSpokenLengthCapIsReached()
    {
        RecordingSynthesizer synthesizer = new();
        StreamingSpeech speech = new(synthesizer, CancellationToken.None, maximumCharacters: 30);

        speech.Add("This first one fits. This second one would not fit. Nor this.");
        speech.Complete();
        await speech.Completion;

        Assert.Equal(["This first one fits."], synthesizer.Spoken);
    }

    [Fact]
    public async Task ReportsTheFirstSentenceExactlyOnce()
    {
        RecordingSynthesizer synthesizer = new();
        int calls = 0;
        StreamingSpeech speech = new(synthesizer, CancellationToken.None, onFirstSentence: () => calls++);

        speech.Add("One. Two. ");
        speech.Add("Three. ");
        speech.Complete();
        await speech.Completion;

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CancellingWhileTheAnswerIsStillStreaming_StopsAndAcceptsNothingMore()
    {
        RecordingSynthesizer synthesizer = new();
        using CancellationTokenSource cancel = new();
        StreamingSpeech speech = new(synthesizer, cancel.Token);

        speech.Add("Spoken before the cancel. ");
        await synthesizer.WaitForAsync(1);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => speech.Completion);
        speech.Add("Never spoken. ");
        speech.Complete();

        Assert.Equal(["Spoken before the cancel."], synthesizer.Spoken);
    }

    [Fact]
    public async Task CancellingWhileSpeaking_EndsPromptly()
    {
        RecordingSynthesizer synthesizer = new() { HoldEachUtterance = true };
        using CancellationTokenSource cancel = new();
        StreamingSpeech speech = new(synthesizer, cancel.Token);

        speech.Add("A long sentence being spoken. ");
        speech.Complete();
        await synthesizer.WaitForAsync(1);

        cancel.Cancel();
        Task finished = await Task.WhenAny(speech.Completion, Task.Delay(TimeSpan.FromSeconds(2)));

        Assert.Same(speech.Completion, finished);
        Assert.True(speech.Completion.IsCanceled);
    }

    [Fact]
    public async Task StopAsync_DropsWhatIsNotYetSpokenAndNeverRepeats()
    {
        // Used when the answer fails part-way: what was said stays said.
        RecordingSynthesizer synthesizer = new() { HoldEachUtterance = true };
        StreamingSpeech speech = new(synthesizer, CancellationToken.None);

        speech.Add("Said. Not said. ");
        await synthesizer.WaitForAsync(1);
        await speech.StopAsync();

        Assert.Equal(["Said."], synthesizer.Spoken);
    }

    /// <summary>Records utterances; optionally holds each one until cancelled.</summary>
    private sealed class RecordingSynthesizer : ISpeechSynthesizer
    {
        private readonly object _gate = new();
        private readonly List<string> _spoken = [];

        internal bool HoldEachUtterance { get; init; }

        internal List<string> Spoken
        {
            get
            {
                lock (_gate)
                {
                    return [.. _spoken];
                }
            }
        }

        public string Description => "recording";

        public async Task SpeakAsync(string text, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _spoken.Add(text);
            }

            if (HoldEachUtterance)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
        }

        public void Cancel()
        {
        }

        public void Dispose()
        {
        }

        internal async Task WaitForAsync(int count)
        {
            for (int i = 0; i < 200 && Spoken.Count < count; i++)
            {
                await Task.Delay(10);
            }
        }
    }
}

internal static class TestRequests
{
    internal static VisionRequest WithTargets() => new(
        "Where is export?",
        new byte[] { 1 },
        100,
        100,
        DateTimeOffset.UnixEpoch,
        new GanderAI.App.Capture.CapturedMonitorInfo(
            new GanderAI.App.Capture.PhysicalScreenBounds(0, 0, 100, 100),
            new GanderAI.App.Capture.PhysicalScreenBounds(0, 0, 100, 100),
            true),
        new GanderAI.App.Capture.PhysicalScreenPoint(1, 1),
        new GanderAI.App.Capture.PhysicalScreenPoint(1, 1),
        new GanderAI.App.Capture.ForegroundWindowInfo(1, "Editor", "editor"),
        requestsTargets: true);
}
