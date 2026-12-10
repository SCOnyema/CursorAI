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
    [InlineData("{\"status\":\"step\",\"action\":{\"type\":\"drag\",\"to\":[1,2]},\"targets\":[]}")]
    [InlineData("{\"status\":\"step\",\"action\":{\"type\":\"key\"},\"targets\":[]}")]
    [InlineData("{\"status\":\"step\",\"action\":\"click\",\"targets\":[]}")]
    [InlineData("[]")]
    public void AMissingOrMalformedAction_IsNone_SoTheUserDoesTheStep(string block)
    {
        Assert.Null(Parse(block).Action);
    }

    [Fact]
    public void TheActingPrompt_OffersClickKeyAndType_AndAsksForRisk()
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
        Assert.Contains("You cannot drag", prompt);
        Assert.Contains("never type passwords", prompt);
        Assert.Contains("{\"type\":\"type\",\"text\":", prompt);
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

public class TypingSafetyTests
{
    private static readonly VisionTarget AddressBar = new("Address bar", new PhysicalScreenBounds(0, 0, 400, 30));

    private static ActionAssessment Assess(string text, string instruction = "I'll type the address.", params VisionTarget[] targets) =>
        ActionSafety.Assess(new ProposedAction(ActionKind.Type, Text: text), instruction, targets.Length == 0 ? [AddressBar] : targets);

    [Fact]
    public void TypingOneLineIntoAField_IsAllowed()
    {
        ActionAssessment verdict = Assess("gmail.com");

        Assert.True(verdict.Allowed);
        Assert.False(verdict.Risky);
    }

    [Fact]
    public void TypingWithNoField_IsRefused()
    {
        Assert.False(ActionSafety.Assess(new ProposedAction(ActionKind.Type, Text: "hi"), "I'll type.", []).Allowed);
    }

    [Theory]
    [InlineData("first line\nsecond line")]
    [InlineData("hello\r")]
    [InlineData("tab\there")]
    public void LineBreaksAndControlCharacters_AreRefused_SoNothingIsSentByAccident(string text)
    {
        Assert.False(Assess(text).Allowed);
    }

    [Fact]
    public void TextOverTheLengthLimit_IsRefused()
    {
        Assert.False(Assess(new string('a', ActionSafety.MaximumTypedLength + 1)).Allowed);
        Assert.True(Assess(new string('a', ActionSafety.MaximumTypedLength)).Allowed);
    }

    [Theory]
    [InlineData("Password")]
    [InlineData("Enter your PIN")]
    [InlineData("Card number")]
    [InlineData("CVV")]
    [InlineData("Verification code")]
    public void SecretFields_AreRefused_WhateverTheModelSays(string label)
    {
        ActionAssessment verdict = Assess("anything", "I'll fill it in.", new VisionTarget(label, new PhysicalScreenBounds(0, 0, 200, 30)));

        Assert.False(verdict.Allowed);
        Assert.Contains("password", verdict.Reason);
    }

    [Fact]
    public void AnInstructionAboutAPassword_IsRefusedEvenIfTheLabelIsBland()
    {
        Assert.False(Assess("hunter2", "I'll type your password into the box.").Allowed);
    }

    [Fact]
    public void TypingIntoAMessageBox_ThatMentionsSending_CarriesAWarning()
    {
        ActionAssessment verdict = Assess("On my way", "I'll type your reply, then you can send it.");

        Assert.True(verdict.Allowed);
        Assert.True(verdict.Risky);
    }

    [Fact]
    public void ATypeAction_IsReadExactlyAsWritten()
    {
        VisionTargetPayload payload = VisionTargetParser.TryParse(
            "I'll type the address.\n" + GuidanceBlock.Marker
            + "\n{\"status\":\"step\",\"action\":{\"type\":\"type\",\"text\":\" gmail.com\"},\"risk\":\"none\",\"targets\":[]}",
            1000,
            1000)!;

        Assert.Equal(new ProposedAction(ActionKind.Type, Text: " gmail.com"), payload.Action);
    }

    [Theory]
    [InlineData("{\"status\":\"step\",\"action\":{\"type\":\"type\"},\"targets\":[]}")]
    [InlineData("{\"status\":\"step\",\"action\":{\"type\":\"type\",\"text\":\"\"},\"targets\":[]}")]
    [InlineData("{\"status\":\"step\",\"action\":{\"type\":\"type\",\"text\":42},\"targets\":[]}")]
    public void ATypeActionWithoutText_IsNone(string block)
    {
        Assert.Null(VisionTargetParser.TryParse($"x\n{GuidanceBlock.Marker}\n{block}", 1000, 1000)!.Action);
    }

    [Fact]
    public void TheDisclosure_SaysTypingNeverGoesIntoPasswordFields()
    {
        Assert.Contains("never types into", PrivacyConsent.DisclosureText);
    }
}

public class ApproveAllSafetyTests
{
    [Theory]
    [InlineData("Enter")]
    [InlineData("Ctrl+Enter")]
    [InlineData("Shift+Enter")]
    public void Enter_AlwaysCarriesAWarning_SoApproveAllNeverPressesItUnseen(string keys)
    {
        ActionAssessment verdict = ActionSafety.Assess(new ProposedAction(ActionKind.Key, keys), "I'll open the address.", []);

        Assert.True(verdict.Allowed);
        Assert.True(verdict.Risky);
        Assert.Contains("submit", verdict.Reason);
    }

    [Theory]
    [InlineData("Ctrl+T")]
    [InlineData("Tab")]
    [InlineData("Escape")]
    public void OrdinaryKeys_CarryNoWarning_SoApproveAllCoversThem(string keys)
    {
        Assert.False(ActionSafety.Assess(new ProposedAction(ActionKind.Key, keys), "I'll press it.", []).Risky);
    }
}

public class ScrollAndElevationTests
{
    private static ProposedAction? ReadAction(string action) =>
        VisionTargetParser.TryParse(
            $"I'll scroll down.\n{GuidanceBlock.Marker}\n{{\"status\":\"step\",\"action\":{action},\"risk\":\"none\",\"targets\":[]}}",
            1000,
            1000)!.Action;

    [Theory]
    [InlineData("{\"type\":\"scroll\",\"direction\":\"down\",\"amount\":4}", 4)]
    [InlineData("{\"type\":\"scroll\",\"direction\":\"up\",\"amount\":2}", -2)]
    [InlineData("{\"type\":\"scroll\",\"direction\":\"down\"}", 3)]
    [InlineData("{\"type\":\"scroll\",\"direction\":\"Down\",\"amount\":50}", 10)]
    [InlineData("{\"type\":\"scroll\",\"direction\":\"up\",\"amount\":0}", -1)]
    public void AScroll_IsReadWithItsDirection_AndHeldToTenNotches(string action, int expected)
    {
        Assert.Equal(new ProposedAction(ActionKind.Scroll, ScrollNotches: expected), ReadAction(action));
    }

    [Theory]
    [InlineData("{\"type\":\"scroll\"}")]
    [InlineData("{\"type\":\"scroll\",\"direction\":\"sideways\"}")]
    public void AScrollWithoutAUsableDirection_IsNone(string action)
    {
        Assert.Null(ReadAction(action));
    }

    [Fact]
    public void Scrolling_IsAllowedWithoutAWarning_ButNeedsAnArea()
    {
        VisionTarget page = new("Results list", new PhysicalScreenBounds(0, 0, 800, 600));
        ProposedAction scroll = new(ActionKind.Scroll, ScrollNotches: 3);

        ActionAssessment verdict = ActionSafety.Assess(scroll, "I'll scroll down the results.", [page]);

        Assert.True(verdict.Allowed);
        Assert.False(verdict.Risky);
        Assert.False(ActionSafety.Assess(scroll, "I'll scroll down.", []).Allowed);
    }

    [Fact]
    public async Task RepeatedScrolls_DoNotCountAsRepeatingSteps()
    {
        ProposedAction scroll = new(ActionKind.Scroll, ScrollNotches: 3);
        WalkthroughStep scrollStep = new("I'll scroll down.", [], GuidanceStatus.Step, scroll);
        Queue<WalkthroughStep> steps = new([scrollStep, scrollStep, scrollStep, scrollStep, new("Done.", [], GuidanceStatus.Done)]);

        WalkthroughOutcome outcome = await WalkthroughRunner.RunAsync(
            "find the settings for me",
            new QueueHost(steps),
            CancellationToken.None,
            acting: true);

        Assert.Equal(WalkthroughOutcome.Completed, outcome);
    }

    [Fact]
    public void TheActingPrompt_OffersScrolling()
    {
        VisionRequest request = new(
            "find it for me",
            new byte[] { 1 },
            1000,
            1000,
            DateTimeOffset.UnixEpoch,
            new CapturedMonitorInfo(new PhysicalScreenBounds(0, 0, 1000, 1000), new PhysicalScreenBounds(0, 0, 1000, 1000), true),
            new PhysicalScreenPoint(1, 1),
            new PhysicalScreenPoint(1, 1),
            new ForegroundWindowInfo(1, "Editor", "editor"),
            requestsTargets: true,
            walkthrough: new WalkthroughContext("find it for me", [], Acting: true));

        Assert.Contains("{\"type\":\"scroll\",\"direction\":\"down\",\"amount\":3}", VisionPromptBuilder.Build(request));
    }

    [Fact]
    public void CursorAIsOwnProcess_IsNeverReportedAsBlocked()
    {
        Assert.False(InputInjector.IsBlockedByElevation((uint)Environment.ProcessId));
        Assert.False(InputInjector.IsBlockedByElevation(0));
    }

    private sealed class QueueHost(Queue<WalkthroughStep> steps) : IWalkthroughHost
    {
        public Task<WalkthroughStep> RunStepAsync(WalkthroughContext context, CancellationToken cancellationToken) =>
            Task.FromResult(steps.Dequeue());

        public Task WaitForUserAsync(WalkthroughStep step, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

public class TaskConversationTests
{
    private static ProposedAction? ReadAction(string action) =>
        VisionTargetParser.TryParse(
            $"I'll do it.\n{GuidanceBlock.Marker}\n{{\"status\":\"step\",\"action\":{action},\"risk\":\"none\",\"targets\":[]}}",
            1000,
            1000)!.Action;

    [Fact]
    public void ARightClick_AndAWait_AreRead()
    {
        Assert.Equal(new ProposedAction(ActionKind.RightClick), ReadAction("{\"type\":\"click\",\"button\":\"right\"}"));
        Assert.Equal(new ProposedAction(ActionKind.Click), ReadAction("{\"type\":\"click\",\"button\":\"left\"}"));
        Assert.Equal(new ProposedAction(ActionKind.Wait), ReadAction("{\"type\":\"wait\"}"));
    }

    [Fact]
    public void ARightClick_NeedsATarget_AndWaitingIsAlwaysAllowed()
    {
        VisionTarget desktop = new("Desktop", new PhysicalScreenBounds(0, 0, 100, 100));

        Assert.True(ActionSafety.Assess(new ProposedAction(ActionKind.RightClick), "I'll right-click the desktop.", [desktop]).Allowed);
        Assert.False(ActionSafety.Assess(new ProposedAction(ActionKind.RightClick), "I'll right-click.", []).Allowed);

        ActionAssessment wait = ActionSafety.Assess(new ProposedAction(ActionKind.Wait), "I'll wait for the page to load.", []);
        Assert.True(wait.Allowed);
        Assert.False(wait.Risky);
    }

    [Theory]
    [InlineData("create a new folder on my desktop")]
    [InlineData("please make a new tab")]
    [InlineData("add a new slide")]
    public void CreatingSomethingNew_IsATask(string request)
    {
        Assert.Equal(WalkthroughKind.Act, WalkthroughIntent.Classify(request));
    }

    [Theory]
    [InlineData("make this paragraph shorter")]
    [InlineData("create a new folder?")]
    public void ContentRequestsAndQuestions_StayQuestions(string request)
    {
        Assert.Null(WalkthroughIntent.Classify(request));
    }

    [Theory]
    [InlineData("stop", true)]
    [InlineData("Cancel.", true)]
    [InlineData("never mind", true)]
    [InlineData("the medium size", false)]
    [InlineData("stop at the second result", false)]
    public void TypedStop_IsRecognised(string message, bool expected)
    {
        Assert.Equal(expected, WalkthroughIntent.IsStopRequest(message));
    }

    [Fact]
    public void WhatTheUserTyped_IsSentWithTheNextStep()
    {
        WalkthroughContext context = new("buy cat toys for me", ["I'll click the search box."], Acting: true, UserMessages: ["the red one"]);
        string prompt = VisionPromptBuilder.Build(Request(context));

        Assert.Contains("What the user has typed to you since", prompt);
        Assert.Contains("- the red one", prompt);
        Assert.Contains("{\"type\":\"wait\"}", prompt);
        Assert.Contains("{\"type\":\"click\",\"button\":\"right\"}", prompt);
    }

    [Fact]
    public void WithNoMessages_NothingIsAdded()
    {
        string prompt = VisionPromptBuilder.Build(Request(new WalkthroughContext("open settings", [], Acting: true)));

        Assert.DoesNotContain("What the user has typed to you since", prompt);
    }

    private static VisionRequest Request(WalkthroughContext context) => new(
        context.Goal,
        new byte[] { 1 },
        1000,
        1000,
        DateTimeOffset.UnixEpoch,
        new CapturedMonitorInfo(new PhysicalScreenBounds(0, 0, 1000, 1000), new PhysicalScreenBounds(0, 0, 1000, 1000), true),
        new PhysicalScreenPoint(1, 1),
        new PhysicalScreenPoint(1, 1),
        new ForegroundWindowInfo(1, "Editor", "editor"),
        requestsTargets: true,
        walkthrough: context);
}
