using CursorAI.App.Capture;
using CursorAI.App.Configuration;
using CursorAI.App.Vision;
using CursorAI.App.Walkthroughs;

namespace CursorAI.Tests;

public class ActIntentTests
{
    [Theory]
    [InlineData("Open a new window in VS Code for me")]
    [InlineData("can you please export this as a PDF for me?")]
    [InlineData("Turn on dark mode for me.")]
    [InlineData("Do it for me")]
    [InlineData("okay do this for me")]
    [InlineData("Can you open a new tab and add gmail.com")]
    [InlineData("Could you please close this window?")]
    [InlineData("close the window")]
    [InlineData("open adobe")]
    [InlineData("please turn on dark mode")]
    [InlineData("I want you to go to settings")]
    [InlineData("create a new folder for me")]
    public void RecognisesRequestsToDoTheTask(string question)
    {
        Assert.Equal(WalkthroughKind.Act, WalkthroughIntent.Classify(question));
    }

    [Theory]
    [InlineData("What does this mean for me?")]
    [InlineData("Is this setting good for me")]
    [InlineData("How do I open a new window?")]
    [InlineData("Open")]
    [InlineData("Show me what this button does")]
    [InlineData("Make this paragraph shorter")]
    [InlineData("Find the bug in this function")]
    [InlineData("Open source licences: which one is this?")]
    public void DoesNotActOnQuestions(string question)
    {
        Assert.Null(WalkthroughIntent.Classify(question));
    }

    [Fact]
    public void ShowMeHow_StillOnlyGuides_EvenWithForMe()
    {
        Assert.Equal(WalkthroughKind.Guide, WalkthroughIntent.Classify("show me how to open settings for me"));
    }
}

public class KeyChordTests
{
    [Theory]
    [InlineData("Ctrl+S", "Ctrl + S")]
    [InlineData("ctrl + shift + n", "Ctrl + Shift + N")]
    [InlineData("Enter", "Enter")]
    [InlineData("Esc", "Escape")]
    [InlineData("Alt+F4", "Alt + F4")]
    [InlineData("Shift+Tab", "Shift + Tab")]
    public void ParsesKeysAsAModelWritesThem(string text, string expected)
    {
        Assert.Equal(expected, KeyChord.TryParse(text)!.DisplayName);
    }

    [Fact]
    public void PressesModifiersInTheOrderWritten()
    {
        KeyChord chord = KeyChord.TryParse("Ctrl+Shift+N")!;

        Assert.Equal([KeyChord.Control, KeyChord.Shift], chord.Modifiers);
        Assert.Equal((ushort)'N', chord.Key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+S+D")]
    [InlineData("Ctrl+Ctrl+S")]
    [InlineData("Hyper+S")]
    [InlineData("F25")]
    [InlineData("type hello")]
    public void RejectsAnythingItDoesNotRecognise(string text)
    {
        Assert.Null(KeyChord.TryParse(text));
    }

    [Fact]
    public void FlagsArrowAndEditingKeysAsExtended()
    {
        Assert.True(KeyChord.TryParse("Delete")!.IsExtended);
        Assert.True(KeyChord.TryParse("Down")!.IsExtended);
        Assert.False(KeyChord.TryParse("Enter")!.IsExtended);
    }
}

public class ActionSafetyTests
{
    private static readonly VisionTarget FileMenu = new("File", new PhysicalScreenBounds(0, 0, 40, 20));

    [Fact]
    public void AnOrdinaryClick_IsAllowedWithoutAWarning()
    {
        ActionAssessment verdict = ActionSafety.Assess(new ProposedAction(ActionKind.Click), "I'll click File.", [FileMenu]);

        Assert.True(verdict.Allowed);
        Assert.False(verdict.Risky);
    }

    [Fact]
    public void AClickWithNothingHighlighted_IsRefused()
    {
        Assert.False(ActionSafety.Assess(new ProposedAction(ActionKind.Click), "I'll click it.", []).Allowed);
    }

    [Theory]
    [InlineData("I'll click Send.", "Send")]
    [InlineData("I'll click the button.", "Delete account")]
    [InlineData("I'll click Buy now.", "Buy now")]
    [InlineData("I'll click Uninstall.", "Uninstall")]
    public void ClicksThatSendPayDeleteOrInstall_CarryAWarning_WhateverTheModelSays(string instruction, string label)
    {
        ActionAssessment verdict = ActionSafety.Assess(
            new ProposedAction(ActionKind.Click, FlaggedRisky: false),
            instruction,
            [new VisionTarget(label, new PhysicalScreenBounds(0, 0, 40, 20))]);

        Assert.True(verdict.Allowed);
        Assert.True(verdict.Risky);
    }

    [Fact]
    public void TheModelsOwnRiskFlag_AddsAWarning()
    {
        ActionAssessment verdict = ActionSafety.Assess(
            new ProposedAction(ActionKind.Click, FlaggedRisky: true), "I'll click Apply.", [FileMenu]);

        Assert.True(verdict.Risky);
    }

    [Theory]
    [InlineData("Win+R")]
    [InlineData("Win+L")]
    [InlineData("Ctrl+Win+D")]
    public void WindowsKeyShortcuts_AreRefused(string keys)
    {
        ActionAssessment verdict = ActionSafety.Assess(new ProposedAction(ActionKind.Key, keys), "I'll press it.", []);

        Assert.False(verdict.Allowed);
    }

    [Fact]
    public void UnknownKeys_AreRefused_RatherThanGuessed()
    {
        Assert.False(ActionSafety.Assess(new ProposedAction(ActionKind.Key, "type hello"), "I'll type.", []).Allowed);
    }

    [Theory]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+W")]
    [InlineData("Ctrl+Q")]
    [InlineData("Delete")]
    public void KeysThatCloseOrDelete_CarryAWarning(string keys)
    {
        ActionAssessment verdict = ActionSafety.Assess(new ProposedAction(ActionKind.Key, keys), "I'll press the keys.", []);

        Assert.True(verdict.Allowed);
        Assert.True(verdict.Risky);
        Assert.NotNull(verdict.Keys);
    }

    [Fact]
    public void AnOrdinaryShortcut_IsAllowedWithItsParsedKeys()
    {
        ActionAssessment verdict = ActionSafety.Assess(new ProposedAction(ActionKind.Key, "Ctrl+Shift+N"), "I'll open a new window.", []);

        Assert.True(verdict.Allowed);
        Assert.False(verdict.Risky);
        Assert.Equal("Ctrl + Shift + N", verdict.Keys!.DisplayName);
    }
}

public class ActionProtocolTests
{
    private static VisionTargetPayload Parse(string block) =>
        VisionTargetParser.TryParse($"I'll click File.\n{GuidanceBlock.Marker}\n{block}", 1000, 1000)!;

    [Fact]
    public void AClickAction_IsRead()
    {
        VisionTargetPayload payload = Parse(
            "{\"status\":\"step\",\"action\":{\"type\":\"click\"},\"risk\":\"none\",\"targets\":[{\"label\":\"File\",\"box_2d\":[0,0,40,60]}]}");

        Assert.Equal(new ProposedAction(ActionKind.Click), payload.Action);
        Assert.Equal("I'll click File.", payload.Answer);
    }

    [Fact]
    public void AKeyAction_AndItsRisk_AreRead()
    {
        VisionTargetPayload payload = Parse(
            "{\"status\":\"step\",\"action\":{\"type\":\"key\",\"keys\":\" Ctrl+W \"},\"risk\":\"confirm\",\"targets\":[]}");

        Assert.Equal(new ProposedAction(ActionKind.Key, "Ctrl+W", FlaggedRisky: true), payload.Action);
    }

    [Theory]
    [InlineData("{\"status\":\"step\",\"action\":null,\"targets\":[]}")]
    [InlineData("{\"status\":\"step\",\"action\":{\"type\":\"type\",\"text\":\"hi\"},\"targets\":[]}")]
    [InlineData("{\"status\":\"step\",\"action\":{\"type\":\"key\"},\"targets\":[]}")]
    [InlineData("{\"status\":\"step\",\"action\":\"click\",\"targets\":[]}")]
    [InlineData("[]")]
    public void AMissingOrMalformedAction_IsNone_SoTheUserDoesTheStep(string block)
    {
        Assert.Null(Parse(block).Action);
    }

    [Fact]
    public void TheActingPrompt_OffersOnlyClickAndKey_AndAsksForRisk()
    {
        VisionRequest request = new(
            "open a new window for me",
            new byte[] { 1 },
            1000,
            1000,
            DateTimeOffset.UnixEpoch,
            new CapturedMonitorInfo(new PhysicalScreenBounds(0, 0, 1000, 1000), new PhysicalScreenBounds(0, 0, 1000, 1000), true),
            new PhysicalScreenPoint(1, 1),
            new PhysicalScreenPoint(1, 1),
            new ForegroundWindowInfo(1, "Editor", "editor"),
            requestsTargets: true,
            walkthrough: new WalkthroughContext("open a new window for me", ["I'll click File."], Acting: true));

        string prompt = VisionPromptBuilder.Build(request);

        Assert.Contains("only once they approve", prompt);
        Assert.Contains("You cannot type text or drag", prompt);
        Assert.Contains("\"risk\"", prompt);
        Assert.Contains("1. I'll click File.", prompt);
        Assert.DoesNotContain("Never list several steps", prompt);
    }

    [Fact]
    public async Task TheRunner_TellsEachStepWhetherItIsActing()
    {
        RecordingHost host = new();

        await WalkthroughRunner.RunAsync("open settings for me", host, CancellationToken.None, acting: true);

        Assert.True(host.Context!.Acting);
    }

    [Fact]
    public void TheDisclosure_SaysActionsNeedApproval()
    {
        Assert.Contains("only after you approve each action", PrivacyConsent.DisclosureText);
        Assert.Equal(5, PrivacyConsent.CurrentVersion);
    }

    private sealed class RecordingHost : IWalkthroughHost
    {
        internal WalkthroughContext? Context { get; private set; }

        public Task<WalkthroughStep> RunStepAsync(WalkthroughContext context, CancellationToken cancellationToken)
        {
            Context = context;
            return Task.FromResult(new WalkthroughStep("Done.", [], GuidanceStatus.Done));
        }

        public Task WaitForUserAsync(WalkthroughStep step, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
