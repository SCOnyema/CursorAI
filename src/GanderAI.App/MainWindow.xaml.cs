using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GanderAI.App.Automation;
using GanderAI.App.Capture;
using GanderAI.App.Configuration;
using GanderAI.App.Diagnostics;
using GanderAI.App.Input;
using GanderAI.App.Models;
using GanderAI.App.Overlay;
using GanderAI.App.Speech;
using GanderAI.App.Ui;
using GanderAI.App.State;
using GanderAI.App.Vision;
using GanderAI.App.Walkthroughs;

namespace GanderAI.App;

public partial class MainWindow : Window
{
    private const double CursorOffsetX = 16;
    private const double CursorOffsetY = 16;
    /// <summary>
    /// The question the Explain shortcut asks: about the one thing under the cursor.
    /// </summary>
    /// <remarks>
    /// The previous wording, "Explain what I'm looking at and what I can do here, starting with
    /// the part I'm pointing at", asked for a tour of the whole screen and got one, every time.
    /// Before that, a development placeholder made every answer open by describing the screen
    /// and the cursor's position.
    /// </remarks>
    private const string ExplainScreenQuestion =
        "What is the thing under my cursor, and what does it do? Answer in one or two sentences.";

    /// <summary>
    /// How long to let an application respond to a walkthrough click (a menu opening, a dialog
    /// appearing) before the screen is looked at again.
    /// </summary>
    private static readonly TimeSpan WalkthroughSettleDelay = TimeSpan.FromMilliseconds(800);

    /// <summary>
    /// How long an action approved in advance is shown before it happens, so it can be read
    /// and stopped.
    /// </summary>
    private static readonly TimeSpan AutoApprovedPause = TimeSpan.FromMilliseconds(1200);

    /// <summary>How long a task waits before looking again when the model asked to wait.</summary>
    private static readonly TimeSpan TaskWaitPause = TimeSpan.FromMilliseconds(2000);
    private static readonly TimeSpan TrackingInterval = TimeSpan.FromMilliseconds(16);

    /// <summary>
    /// Longest a single utterance may run. With push-to-talk this is a ceiling on holding the
    /// key rather than a silence timeout, so it is longer than the legacy engine needed.
    /// </summary>
    private static readonly TimeSpan VoiceListenTimeout = TimeSpan.FromSeconds(20);

    private readonly BuddyStateManager _buddyStateManager;
    private readonly DispatcherTimer _cursorTrackingTimer;
    private readonly ScreenCaptureService _screenCaptureService = new();
    private readonly VisionService _visionService;
    private readonly LocalSpeechServices _speechServices;
    private readonly GuidanceOverlayWindow _guidanceOverlay = new();
    private readonly IUiElementSource _uiElements = new UiAutomationElementSource();
    private readonly ResponsePanelWindow _responsePanel = new();
    private HotkeyService? _hotkeyService;
    private CancellationTokenSource? _visionCancellationSource;
    private Storyboard? _activeStateStoryboard;
    private bool _cleanupComplete;
    private volatile bool _isShuttingDown;
    private bool _isSettingsOpen;
    private bool _isConsentOpen;
    private TrayIconHost? _trayIcon;

    /// <summary>The walkthrough in progress, if any. Explain advances it instead of asking.</summary>
    private WalkthroughHost? _walkthrough;

    public MainWindow()
    {
        InitializeComponent();

        _buddyStateManager = ((App)Application.Current).BuddyStateManager;
        _visionService = ((App)Application.Current).VisionService;
        _speechServices = ((App)Application.Current).SpeechServices;

        _cursorTrackingTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TrackingInterval
        };
        _cursorTrackingTimer.Tick += CursorTrackingTimer_Tick;

        _buddyStateManager.StateChanged += BuddyStateManager_StateChanged;
        SourceInitialized += MainWindow_SourceInitialized;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        SourceInitialized -= MainWindow_SourceInitialized;

        try
        {
            nint windowHandle = new WindowInteropHelper(this).Handle;
            NativeMethods.EnableClickThrough(windowHandle);

            if (!NativeMethods.TryExcludeFromCapture(windowHandle))
            {
                Console.Error.WriteLine(
                    "Warning: the buddy window could not be excluded from screen capture, so it "
                    + "may appear in captures and occlude what the cursor is pointing at.");
            }

            HwndSource source = HwndSource.FromHwnd(windowHandle)
                ?? throw new InvalidOperationException("Could not access the buddy window's native message source.");

            if (_hotkeyService is not null)
            {
                throw new InvalidOperationException("The Gander AI hotkeys are already initialized.");
            }

            HotkeyConfiguration configuration = HotkeyConfiguration.FromEnvironment();
            _hotkeyService = new HotkeyService(source, configuration);
            _hotkeyService.ActivationHotkeyPressed += HotkeyService_ActivationHotkeyPressed;
            _hotkeyService.CaptureHotkeyPressed += HotkeyService_CaptureHotkeyPressed;
            _hotkeyService.VisionHotkeyPressed += HotkeyService_VisionHotkeyPressed;
            _hotkeyService.QuitHotkeyPressed += HotkeyService_QuitHotkeyPressed;
            _hotkeyService.TypeHotkeyPressed += HotkeyService_TypeHotkeyPressed;
            _hotkeyService.SettingsHotkeyPressed += HotkeyService_SettingsHotkeyPressed;
            _hotkeyService.StopHotkeyPressed += HotkeyService_StopHotkeyPressed;
            _responsePanel.ApproveRequested += (_, _) => _walkthrough?.Advance();
            _responsePanel.ApproveAllRequested += (_, _) => _walkthrough?.ApproveAll();
            _responsePanel.QuestionSubmitted += ResponsePanel_QuestionSubmitted;
            _responsePanel.CancelRequested += ResponsePanel_CancelRequested;
            _responsePanel.ProviderDisplayName = ((App)Application.Current).ProviderDisplayName;

            if (_hotkeyService.UnavailableHotkeys.Count > 0)
            {
                Console.Error.WriteLine(
                    "Warning: these Gander AI shortcuts are already owned by another application "
                    + "and will not respond:");
                foreach (string hotkey in _hotkeyService.UnavailableHotkeys)
                {
                    Console.Error.WriteLine($"  - {hotkey}");
                }
            }

            ApplyBuddyState(_buddyStateManager.CurrentState);
            UpdateBuddyPosition();
            _cursorTrackingTimer.Start();

            CreateTrayIcon(configuration);
            EnsureConsent();
            PromptForCredentialsIfMissing();
            ShowShortcuts();
        }
        catch
        {
            Cleanup();
            throw;
        }
    }

    private async void HotkeyService_ActivationHotkeyPressed(object? sender, EventArgs e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        if (_speechServices.CanListen)
        {
            await RunVoiceTurnAsync();
            return;
        }

        // Without a recogniser the shortcut keeps its old cosmetic behaviour, so the buddy
        // still has a visible Listening state to look at during development.
        BuddyState nextState = _buddyStateManager.CurrentState == BuddyState.Idle
            ? BuddyState.Listening
            : BuddyState.Idle;

        if (!_buddyStateManager.SetState(nextState))
        {
            Console.WriteLine(
                "Idle/listening toggle ignored: a request is in flight and owns the buddy state.");
        }
    }

    private async void HotkeyService_CaptureHotkeyPressed(object? sender, EventArgs e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        try
        {
            // The capture itself stays on the UI thread on purpose. ScreenCaptureService reads
            // GetCursorPos internally, so running it after a thread hop would sample the cursor
            // later than the keypress and drift the one coordinate this product is grounded on.
            // BitBlt costs a few milliseconds; PNG encoding a 1080p frame costs far more, so
            // only encoding and file I/O move off-thread. The frame is already Freeze()d, which
            // is what makes handing it across threads safe.
            CapturedFrame frame = _screenCaptureService.CaptureMonitorContainingCursor();
            string baseDirectory = Environment.CurrentDirectory;
            DevelopmentCaptureArtifacts artifacts = await Task.Run(
                () => DevelopmentCaptureStorage.Save(frame, baseDirectory));

            if (_isShuttingDown)
            {
                return;
            }

            CapturedMonitorInfo monitor = frame.Monitor;

            Console.WriteLine("Screen captured");
            Console.WriteLine(
                $"Monitor bounds: X={monitor.Bounds.X} Y={monitor.Bounds.Y} "
                + $"Width={monitor.Bounds.Width} Height={monitor.Bounds.Height}");
            Console.WriteLine(
                $"Work area: X={monitor.WorkArea.X} Y={monitor.WorkArea.Y} "
                + $"Width={monitor.WorkArea.Width} Height={monitor.WorkArea.Height}");
            Console.WriteLine($"Primary monitor: {monitor.IsPrimary}");
            Console.WriteLine(
                $"Cursor: screen=({frame.CursorScreenPosition.X},{frame.CursorScreenPosition.Y}) "
                + $"capture=({frame.CursorPositionInImage.X},{frame.CursorPositionInImage.Y})");
            Console.WriteLine(
                $"Foreground: title={frame.ForegroundWindow.Title ?? "<unavailable>"} "
                + $"process={frame.ForegroundWindow.ProcessName ?? "<unavailable>"}");
            Console.WriteLine($"Image: {frame.PixelWidth}x{frame.PixelHeight}");
            Console.WriteLine($"Saved PNG: {artifacts.PngPath}");
            Console.WriteLine($"Saved JSON: {artifacts.JsonPath}");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Screen capture failed: {exception.Message}");
            Debug.WriteLine($"Screen capture failed: {exception}");
        }
    }

    private async void HotkeyService_VisionHotkeyPressed(object? sender, EventArgs e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        // During a walkthrough this shortcut means "I've done this step", for steps a click
        // cannot signal, such as typing into a field.
        if (_walkthrough is { } walkthrough)
        {
            walkthrough.Advance();
            return;
        }

        // Ownership is taken before the capture so a second press during capture is rejected
        // as well, and so the scope restores whatever state was current beforehand.
        if (!CanSendScreen())
        {
            return;
        }

        IBuddyActivity? activity = _buddyStateManager.TryBeginActivity(BuddyState.Thinking);
        if (activity is null)
        {
            Console.WriteLine("Vision analysis is already running; duplicate activation ignored.");
            return;
        }

        _guidanceOverlay.HideGuidance();

        CancellationTokenSource cancellationSource = new();
        _visionCancellationSource = cancellationSource;
        Stopwatch elapsed = Stopwatch.StartNew();
        TurnTimeline timeline = BeginTimeline("explain");
        string outcome = "failed";

        try
        {
            CapturedFrame frame = _screenCaptureService.CaptureMonitorContainingCursor();
            timeline.Mark(TurnStage.CaptureDone);

            Console.WriteLine("Vision analysis started.");
            if (await AskAndRespondAsync(
                    activity, ExplainScreenQuestion, frame, timeline, "Vision analysis", elapsed,
                    cancellationSource.Token) is not null)
            {
                outcome = "completed";
            }
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
            ReportCancelled("Vision analysis", elapsed.Elapsed);
        }
        catch (Exception exception)
        {
            ReportFailure("Vision analysis failed", exception, elapsed.Elapsed);
        }
        finally
        {
            if (ReferenceEquals(_visionCancellationSource, cancellationSource))
            {
                _visionCancellationSource = null;
            }

            cancellationSource.Dispose();

            // Restores the state that was current before this request, rather than assuming Idle.
            activity.Dispose();
            timeline.Complete(outcome);
        }
    }

    /// <summary>
    /// Renders the metadata a provider reported. Absent values are omitted rather than shown as
    /// zero, because providers differ in what they report and zero would be a different claim.
    /// </summary>
    /// <summary>
    /// Draws the located elements and moves the buddy to Guiding. Does nothing when the
    /// provider reported no targets, which is the normal case for a plain description.
    /// </summary>
    /// <returns>The targets drawn, snapped where possible; empty when none were.</returns>
    private async Task<IReadOnlyList<VisionTarget>> ShowGuidance(
        IBuddyActivity activity,
        CapturedFrame frame,
        VisionResult result,
        bool persistent = false)
    {
        if (_isShuttingDown || result.Targets is not { Count: > 0 } targets)
        {
            return [];
        }

        // Refine the model's estimates with real element bounds where the application
        // exposes them, silently changing nothing on windows that report no usable elements.
        // Off the UI thread: a large window such as VS Code takes most of a second to read, and
        // the buddy and panel would freeze meanwhile.
        IReadOnlyList<VisionTarget> refined = await Task.Run(() => SnapToUiElements(frame, targets));
        if (_isShuttingDown)
        {
            return [];
        }

        Console.WriteLine($"Guidance targets: {string.Join(", ", refined.Select(t => t.Label))}");
        _guidanceOverlay.ShowGuidance(frame.Monitor, refined, frame.PixelWidth, frame.PixelHeight, persistent);
        activity.SetState(BuddyState.Guiding);
        return refined;
    }

    /// <summary>
    /// Snaps targets to UI Automation element bounds, reporting what it managed to refine.
    /// Any failure here falls back to the model's own coordinates rather than losing guidance.
    /// </summary>
    private IReadOnlyList<VisionTarget> SnapToUiElements(
        CapturedFrame frame,
        IReadOnlyList<VisionTarget> targets)
    {
        try
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            IReadOnlyList<UiElement> elements = _uiElements.GetElements(frame.ForegroundWindow.WindowHandle);
            IReadOnlyList<VisionTarget> refined = TargetSnapper.Snap(targets, elements, frame.Monitor.Bounds);

            int changed = 0;
            for (int i = 0; i < targets.Count && i < refined.Count; i++)
            {
                if (targets[i].Bounds != refined[i].Bounds)
                {
                    changed++;
                }
            }

            Console.WriteLine(
                $"UI Automation: {elements.Count} elements from {frame.ForegroundWindow.ProcessName ?? "unknown program"} "
                + $"in {elapsed.ElapsedMilliseconds} ms, "
                + $"{changed} of {targets.Count} targets snapped to exact bounds."
                + (elements.Count == 0
                    ? " This window exposes no usable elements, so model coordinates are used."
                    : string.Empty));

            return refined;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(
                $"UI Automation refinement skipped ({exception.GetType().Name}); "
                + "using the model's coordinates.");
            Debug.WriteLine($"UI Automation refinement failed: {exception}");
            return targets;
        }
    }

    private static string DescribeResult(VisionResult result)
    {
        List<string> parts = [];

        // First, because a backup vendor receiving the screen is the thing to notice.
        if (result.FallbackNote is { } note)
        {
            parts.Add($"answered by {result.AnsweredBy} ({note})");
        }

        if (!string.IsNullOrWhiteSpace(result.Model))
        {
            parts.Add($"model={result.Model}");
        }

        if (result.Latency is { } latency)
        {
            parts.Add($"latency={latency.TotalSeconds:F1}s");
        }

        if (result.Usage is { } usage)
        {
            if (usage.TotalTokens is { } total)
            {
                parts.Add($"tokens={total}");
            }

            if (usage.InputTokens is { } input)
            {
                parts.Add($"in={input}");
            }

            if (usage.OutputTokens is { } output)
            {
                parts.Add($"out={output}");
            }

            if (usage.ThoughtTokens is { } thoughts)
            {
                parts.Add($"thinking={thoughts}");
            }
        }

        if (result.FollowUpTurns > 0)
        {
            // Visible so a follow-up is never sent with history the user did not expect.
            parts.Add($"follow-up to {result.FollowUpTurns} earlier");
        }

        return parts.Count == 0
            ? "No provider metadata reported."
            : string.Join("  ", parts);
    }

    /// <summary>
    /// The only way to stop Gander AI from the keyboard. The buddy window is click-through with
    /// no taskbar entry or tray icon, so before this a running instance could only be ended
    /// through Task Manager - and a forgotten one locks the build output.
    /// </summary>
    /// <summary>
    /// Creates the notification-area icon. Failing to create it is reported but not fatal: the
    /// shortcuts still work, and losing the tray icon should not lose the application.
    /// </summary>
    private void CreateTrayIcon(HotkeyConfiguration configuration)
    {
        try
        {
            _trayIcon = new TrayIconHost(
                configuration,
                new TrayActions(
                    Ask: () => HotkeyService_ActivationHotkeyPressed(this, EventArgs.Empty),
                    Type: () => HotkeyService_TypeHotkeyPressed(this, EventArgs.Empty),
                    Describe: () => HotkeyService_VisionHotkeyPressed(this, EventArgs.Empty),
                    Capture: () => HotkeyService_CaptureHotkeyPressed(this, EventArgs.Empty),
                    Cancel: CancelActiveRequest,
                    NewConversation: StartNewConversation,
                    ShowShortcuts: ShowShortcuts,
                    OpenSettings: ShowSettings,
                    Quit: () => HotkeyService_QuitHotkeyPressed(this, EventArgs.Empty)));
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(
                $"Could not create the tray icon: {exception.GetType().Name}: {exception.Message}");
            Debug.WriteLine($"Tray icon failed: {exception}");
        }
    }

    /// <summary>
    /// Lists the shortcuts and the engines in use. Shown once at startup and from the tray,
    /// because nothing else tells a new user that any shortcut exists.
    /// </summary>
    private void ShowShortcuts()
    {
        if (_isShuttingDown)
        {
            return;
        }

        HotkeyConfiguration keys = HotkeyConfiguration.FromEnvironment();
        App app = (App)Application.Current;

        string unavailable = _hotkeyService?.UnavailableHotkeys.Count > 0
            ? Environment.NewLine + Environment.NewLine + "Unavailable (owned by another app): "
              + string.Join("; ", _hotkeyService.UnavailableHotkeys)
            : string.Empty;

        string body =
            $"{keys.Activation.DisplayName}  -  hold and speak, release to ask"
            + Environment.NewLine
            + $"{keys.Type.DisplayName}  -  type a question"
            + Environment.NewLine
            + $"{keys.Vision.DisplayName}  -  explain what is under the cursor"
            + Environment.NewLine
            + $"{keys.Capture.DisplayName}  -  save a screenshot, nothing sent"
            + Environment.NewLine
            + $"{keys.Settings.DisplayName}  -  settings"
            + Environment.NewLine
            + $"{keys.Stop.DisplayName}  -  stop whatever Gander AI is doing"
            + Environment.NewLine
            + $"{keys.Quit.DisplayName}  -  quit"
            + Environment.NewLine + Environment.NewLine
            + "Say \"show me how to...\" for a step-by-step walkthrough, or \"... for me\" to have "
            + "Gander AI do it, approving each action."
            + Environment.NewLine + Environment.NewLine
            + "Follow-up questions remember the last few answers. Start a new conversation from "
            + "the tray menu, or wait ten minutes."
            + unavailable;

        string engines = $"{app.ProviderDisplayName} - "
            + $"{_speechServices.Recognizer?.Description ?? "no speech input"} - "
            + $"{_speechServices.Synthesizer?.Description ?? "no speech output"}";

        _responsePanel.ShowAnswer(body, engines);
    }

    /// <summary>
    /// Forgets the conversation so the next question starts fresh. Without it the only reset is
    /// the idle timeout, which is no help when changing subject straight away.
    /// </summary>
    private void StartNewConversation()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _visionService.Conversation.Clear();
        Console.WriteLine("Conversation cleared.");
        _responsePanel.ShowAnswer(
            "Started a new conversation. The next question will not refer to earlier ones.",
            "Nothing from the earlier conversation will be sent.");
    }

    private void HotkeyService_SettingsHotkeyPressed(object? sender, EventArgs e)
    {
        if (!_isShuttingDown)
        {
            ShowSettings();
        }
    }

    /// <summary>
    /// Opens settings modally. One at a time, because two windows editing the same stored file
    /// would have the last save win silently.
    /// </summary>
    private void ShowSettings()
    {
        if (_isSettingsOpen)
        {
            return;
        }

        _isSettingsOpen = true;
        try
        {
            SettingsWindow settings = new() { Owner = null };
            if (settings.ShowDialog() == true)
            {
                ApplyProviderSelection();
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Could not open settings: {exception.GetType().Name}: {exception.Message}");
            Debug.WriteLine($"Settings window failed: {exception}");
        }
        finally
        {
            _isSettingsOpen = false;
        }
    }

    /// <summary>
    /// Switches to the provider just saved in settings, without a restart. A provider that
    /// cannot be built is shown rather than swallowed, and nothing falls back to another one.
    /// </summary>
    private void ApplyProviderSelection()
    {
        App app = (App)Application.Current;
        try
        {
            if (app.ApplyProviderSelection())
            {
                _responsePanel.ProviderDisplayName = app.ProviderDisplayName;
            }
        }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine($"Could not switch provider: {exception.Message}");
            _responsePanel.ShowFailure(
                "The provider chosen in settings could not be started." + Environment.NewLine
                + Environment.NewLine + exception.Message);
        }
    }

    /// <summary>
    /// Shows the privacy disclosure when it has not been accepted for the current version, and
    /// returns whether sending is permitted. Called at startup and again before each external
    /// request, so a declined session can be reconsidered without restarting.
    /// </summary>
    private bool EnsureConsent()
    {
        if (PrivacyConsent.IsAccepted(AppConfiguration.Settings))
        {
            return true;
        }

        if (_isConsentOpen)
        {
            return false;
        }

        _isConsentOpen = true;
        try
        {
            ConsentWindow consent = new();
            consent.ShowDialog();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(
                $"Could not show the privacy disclosure: {exception.GetType().Name}: {exception.Message}");
            Debug.WriteLine($"Consent window failed: {exception}");
            // Never fail open: without agreement, nothing is sent.
            return false;
        }
        finally
        {
            _isConsentOpen = false;
        }

        return PrivacyConsent.IsAccepted(AppConfiguration.Settings);
    }

    /// <summary>
    /// Gate for every path that sends the screen off the machine. Declining leaves local-only
    /// capture working, so this reports rather than disables the application.
    /// </summary>
    private bool CanSendScreen()
    {
        if (EnsureConsent())
        {
            return true;
        }

        Console.WriteLine("Request not sent: the privacy disclosure has not been accepted.");
        _responsePanel.ShowFailure(
            "Nothing was sent." + Environment.NewLine + Environment.NewLine
            + "Gander AI is in local-only mode because the privacy disclosure was declined. "
            + "Local screenshots still work. Press the settings shortcut and restart to be "
            + "asked again.");
        return false;
    }

    /// <summary>
    /// On a first run with no credential anywhere, says so and opens settings. Otherwise the
    /// first thing a new user would see is an authentication failure they cannot act on.
    /// </summary>
    private void PromptForCredentialsIfMissing()
    {
        bool hasEnvironmentKey = AppConfiguration.IsOverriddenByEnvironment("GEMINI_API_KEY")
            || AppConfiguration.IsOverriddenByEnvironment("OPENAI_API_KEY")
            || AppConfiguration.IsOverriddenByEnvironment("ANTHROPIC_API_KEY");

        if (hasEnvironmentKey || AppConfiguration.Settings.HasAnyCredential)
        {
            return;
        }

        Console.WriteLine("No API key is configured yet; opening settings.");
        _responsePanel.ShowFailure(
            "No API key is configured yet." + Environment.NewLine + Environment.NewLine
            + "Paste one into the settings window that just opened. A free Gemini key can be "
            + "created at aistudio.google.com/apikey.");
        ShowSettings();
    }

    private void HotkeyService_TypeHotkeyPressed(object? sender, EventArgs e)
    {
        if (!_isShuttingDown)
        {
            _responsePanel.ShowForTyping();
        }
    }

    /// <summary>
    /// Runs a typed question through exactly the same pipeline as a spoken one, so typing is a
    /// different input rather than a different feature.
    /// </summary>
    private void ResponsePanel_CancelRequested(object? sender, EventArgs e)
    {
        CancelActiveRequest();
    }

    /// <summary>
    /// Abandons the request in flight, if any.
    /// </summary>
    /// <remarks>
    /// A request can take over a minute on a throttled free tier, and until this existed the
    /// only way to stop one was to quit the application. Cancelling stops Gander AI waiting; it
    /// cannot un-send a request that has already left, so the provider's daily allowance may
    /// still have been spent. The panel says so rather than implying a refund.
    /// </remarks>
    private void CancelActiveRequest()
    {
        CancellationTokenSource? active = _visionCancellationSource;

        if (active is null || active.IsCancellationRequested)
        {
            Console.WriteLine("Nothing to cancel.");
            return;
        }

        Console.WriteLine("Cancelling the request in flight.");

        // Only stop playback if something is actually being spoken: Piper's Cancel restarts the
        // process, which costs a model reload, so doing it mid-vision-call would be wasteful.
        if (_buddyStateManager.CurrentState == BuddyState.Responding)
        {
            _speechServices.Synthesizer?.Cancel();
        }

        try
        {
            active.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It completed between the null check and here, which is not a failure.
        }
    }

    private async void ResponsePanel_QuestionSubmitted(object? sender, string question)
    {
        if (_isShuttingDown || string.IsNullOrWhiteSpace(question))
        {
            return;
        }

        // While a task or walkthrough runs, typing talks to it. It used to be dropped because
        // the task held the buddy, which looked like Gander AI ignoring the user.
        if (_walkthrough is { } running)
        {
            if (WalkthroughIntent.IsStopRequest(question))
            {
                HotkeyService_StopHotkeyPressed(this, EventArgs.Empty);
                return;
            }

            if (WalkthroughIntent.Classify(question) is null)
            {
                FileLog.WriteConsoleOnly($"Typed during the task: {question}");
                running.Reply(question);
                return;
            }

            // A new task replaces the one in progress.
            Console.WriteLine("A new task was typed; stopping the current one first.");
            CancelActiveRequest();
            if (!await WaitUntilIdleAsync())
            {
                Console.WriteLine("The previous task did not stop in time; new task not started.");
                return;
            }
        }

        if (!CanSendScreen())
        {
            return;
        }

        IBuddyActivity? activity = _buddyStateManager.TryBeginActivity(BuddyState.Thinking);
        if (activity is null)
        {
            Console.WriteLine("Typed question ignored: a request is already in flight.");
            return;
        }

        _guidanceOverlay.HideGuidance();
        CancellationTokenSource cancellationSource = new();
        _visionCancellationSource = cancellationSource;
        Stopwatch elapsed = Stopwatch.StartNew();
        TurnTimeline timeline = BeginTimeline("typed");
        string outcome = "failed";

        try
        {
            FileLog.WriteConsoleOnly($"Typed: {question}");
            if (WalkthroughIntent.Classify(question) is { } kind)
            {
                outcome = await RunWalkthroughAsync(activity, question, kind, elapsed, cancellationSource.Token);
                return;
            }

            CapturedFrame frame = _screenCaptureService.CaptureMonitorContainingCursor();
            timeline.Mark(TurnStage.CaptureDone);

            if (await AskAndRespondAsync(
                    activity, question, frame, timeline, "Typed question", elapsed,
                    cancellationSource.Token) is null)
            {
                return;
            }

            outcome = "completed";
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
            ReportCancelled("Typed question", elapsed.Elapsed);
        }
        catch (Exception exception)
        {
            ReportFailure("Typed question failed", exception, elapsed.Elapsed);
        }
        finally
        {
            if (ReferenceEquals(_visionCancellationSource, cancellationSource))
            {
                _visionCancellationSource = null;
            }

            cancellationSource.Dispose();
            activity.Dispose();
            timeline.Complete(outcome);
        }
    }

    /// <summary>
    /// Reports a failure to the console and to the panel. Console-only reporting is invisible
    /// unless Gander AI was launched from a terminal, which is how failures used to go unnoticed.
    /// </summary>
    /// <summary>
    /// Reports an abandoned request. Separate from ReportFailure because cancelling is the user
    /// getting what they asked for, not something going wrong.
    /// </summary>
    private void ReportCancelled(string what, TimeSpan elapsed)
    {
        Console.WriteLine($"{what} cancelled after {elapsed.TotalSeconds:F1} seconds.");

        if (!_isShuttingDown)
        {
            _responsePanel.ShowCancelled();
        }
    }

    private void ReportFailure(string what, Exception exception, TimeSpan elapsed)
    {
        // The exception's own message is kept: a bare type name gave a tester
        // "FileNotFoundException" with advice about networks and quotas, when the missing file
        // was a local DLL and the message said so.
        string detail = exception is InvalidOperationException
            ? exception.Message
            : $"{exception.GetType().Name}: {exception.Message}";

        Console.Error.WriteLine($"{what} after {elapsed.TotalSeconds:F1} seconds.");
        Console.Error.WriteLine(detail);

        // The full exception goes to the log file too, so a tester's log is enough to diagnose
        // a failure without reproducing it.
        Console.Error.WriteLine(exception.ToString());
        Debug.WriteLine($"{what}: {exception}");

        if (!_isShuttingDown)
        {
            _responsePanel.ShowFailure($"{what}.{Environment.NewLine}{Environment.NewLine}{detail}");
        }
    }

    /// <summary>
    /// Stops whatever is running: a request, speech, a walkthrough, or a task Gander AI is
    /// doing. Works from any application, unlike Escape, which needs the panel focused.
    /// </summary>
    private void HotkeyService_StopHotkeyPressed(object? sender, EventArgs e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        Console.WriteLine("Stop requested.");
        _speechServices.Synthesizer?.Cancel();
        CancelActiveRequest();
    }

    private void HotkeyService_QuitHotkeyPressed(object? sender, EventArgs e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        Console.WriteLine("Quit requested; shutting down.");
        _visionCancellationSource?.Cancel();
        _speechServices.Synthesizer?.Cancel();
        Application.Current.Shutdown();
    }

    private void BuddyStateManager_StateChanged(object? sender, BuddyStateChangedEventArgs e)
    {
        if (_isShuttingDown || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            BuddyState state = e.CurrentState;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!_isShuttingDown)
                {
                    ApplyBuddyState(state);
                }
            });
            return;
        }

        ApplyBuddyState(e.CurrentState);
    }

    private void ApplyBuddyState(BuddyState state)
    {
        _responsePanel.SetStatus(state);

        ResetStateVisuals();

        switch (state)
        {
            case BuddyState.Idle:
                break;
            case BuddyState.Listening:
                StartStateVisual(ListeningIndicator, "ListeningStoryboard");
                break;
            case BuddyState.Thinking:
                StartStateVisual(ThinkingIndicator, "ThinkingStoryboard");
                break;
            case BuddyState.Responding:
                StartStateVisual(RespondingIndicator, "RespondingStoryboard");
                break;
            case BuddyState.Guiding:
                StartStateVisual(GuidingIndicator, "GuidingStoryboard");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown buddy state.");
        }
    }

    private void StartStateVisual(FrameworkElement indicator, string storyboardResourceKey)
    {
        indicator.Visibility = Visibility.Visible;
        _activeStateStoryboard = (Storyboard)FindResource(storyboardResourceKey);
        _activeStateStoryboard.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
    }

    private void ResetStateVisuals()
    {
        _activeStateStoryboard?.Remove(this);
        _activeStateStoryboard = null;

        ListeningIndicator.Visibility = Visibility.Collapsed;
        ThinkingIndicator.Visibility = Visibility.Collapsed;
        RespondingIndicator.Visibility = Visibility.Collapsed;
        GuidingIndicator.Visibility = Visibility.Collapsed;
    }

    private void CursorTrackingTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isShuttingDown)
        {
            UpdateBuddyPosition();
        }
    }

    private void UpdateBuddyPosition()
    {
        if (!NativeMethods.GetCursorPos(out NativeMethods.NativePoint cursorPosition)
            || !NativeMethods.TryGetCursorWorkArea(cursorPosition, out NativeMethods.NativeRect nativeWorkArea))
        {
            return;
        }

        HwndSource? source = PresentationSource.FromVisual(this) as HwndSource;
        if (source?.CompositionTarget is not { } compositionTarget)
        {
            return;
        }

        Matrix fromDevice = compositionTarget.TransformFromDevice;
        Point cursorPositionInDips = fromDevice.Transform(new Point(cursorPosition.X, cursorPosition.Y));
        Point workAreaTopLeft = fromDevice.Transform(new Point(nativeWorkArea.Left, nativeWorkArea.Top));
        Point workAreaBottomRight = fromDevice.Transform(new Point(nativeWorkArea.Right, nativeWorkArea.Bottom));
        Rect workAreaInDips = new(workAreaTopLeft, workAreaBottomRight);

        Point buddyPosition = BuddyPositioning.Calculate(
            cursorPositionInDips,
            workAreaInDips,
            new Size(ActualWidth, ActualHeight),
            new Vector(CursorOffsetX, CursorOffsetY));

        Left = buddyPosition.X;
        Top = buddyPosition.Y;
    }

    /// <summary>
    /// One spoken turn: listen, capture the screen, analyse it, then speak the answer.
    /// Listening, Thinking and Responding all happen inside a single activity so the buddy's
    /// visual advances without ambient writers being able to interrupt it.
    /// </summary>
    private async Task RunVoiceTurnAsync()
    {
        if (!CanSendScreen())
        {
            return;
        }

        IBuddyActivity? activity = _buddyStateManager.TryBeginActivity(BuddyState.Listening);
        if (activity is null)
        {
            Console.WriteLine("Voice turn ignored: a request is already in flight.");
            return;
        }

        // Guidance from the previous turn is stale the moment a new one starts.
        _guidanceOverlay.HideGuidance();

        CancellationTokenSource cancellationSource = new();
        _visionCancellationSource = cancellationSource;
        Stopwatch elapsed = Stopwatch.StartNew();
        TurnTimeline timeline = BeginTimeline("voice");
        string outcome = "failed";

        try
        {
            // Push-to-talk: record while the Ask shortcut's key is still physically held.
            // RegisterHotKey reports the press but never the release, so the release has to be
            // polled. Whisper cannot stream, so it needs an explicit end to the utterance.
            uint talkKey = HotkeyConfiguration.FromEnvironment().Activation.VirtualKey;
            Console.WriteLine("Listening... (hold the Ask shortcut while speaking)");

            string? question = await _speechServices.Recognizer!.RecognizeOnceAsync(
                VoiceListenTimeout,
                () => NativeMethods.IsKeyDown(talkKey),
                cancellationSource.Token);

            if (string.IsNullOrWhiteSpace(question))
            {
                outcome = "no_speech";
                Console.WriteLine("Nothing was recognised; voice turn abandoned.");
                _responsePanel.ShowFailure(
                    "I did not catch that." + Environment.NewLine + Environment.NewLine
                    + "Try again, or type your question instead.");
                return;
            }

            FileLog.WriteConsoleOnly($"Heard: {question}");
            if (WalkthroughIntent.Classify(question) is { } kind)
            {
                outcome = await RunWalkthroughAsync(activity, question, kind, elapsed, cancellationSource.Token);
                return;
            }

            // Capture only after the question is known, so the screen reflects what is being
            // asked about rather than whatever was showing when the hotkey was pressed.
            CapturedFrame frame = _screenCaptureService.CaptureMonitorContainingCursor();
            timeline.Mark(TurnStage.CaptureDone);
            activity.SetState(BuddyState.Thinking);

            if (await AskAndRespondAsync(
                    activity, question, frame, timeline, "Voice turn", elapsed,
                    cancellationSource.Token) is null)
            {
                return;
            }

            outcome = "completed";
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
            ReportCancelled("Voice turn", elapsed.Elapsed);
        }
        catch (Exception exception)
        {
            ReportFailure("Voice turn failed", exception, elapsed.Elapsed);
        }
        finally
        {
            if (ReferenceEquals(_visionCancellationSource, cancellationSource))
            {
                _visionCancellationSource = null;
            }

            cancellationSource.Dispose();
            activity.Dispose();
            timeline.Complete(outcome);
        }
    }

    /// <summary>
    /// Starts timing a turn. Engine descriptions are recorded so a log line says which
    /// recogniser and provider produced its numbers.
    /// </summary>
    private TurnTimeline BeginTimeline(string kind)
    {
        TurnTimeline timeline = TurnTimeline.Begin(kind);
        timeline.Set("recognizer", _speechServices.Recognizer?.Description);
        timeline.Set("synthesizer", _speechServices.Synthesizer?.Description);
        timeline.Set("provider", ((App)Application.Current).ProviderDisplayName);
        return timeline;
    }

    private static void RecordResult(TurnTimeline timeline, VisionResult result)
    {
        timeline.Mark(TurnStage.ResponseParsed);
        timeline.Set("model", result.Model);
        timeline.Set("answered_by", result.AnsweredBy);
        timeline.Set("total_tokens", result.Usage?.TotalTokens);
        timeline.Set("input_tokens", result.Usage?.InputTokens);
        timeline.Set("output_tokens", result.Usage?.OutputTokens);
        timeline.Set("thought_tokens", result.Usage?.ThoughtTokens);
        timeline.Set("provider_latency_ms", result.Latency is { } latency
            ? Math.Round(latency.TotalMilliseconds, 1)
            : (double?)null);
        timeline.Set("targets", result.Targets?.Count ?? 0);
        timeline.Set("follow_up_turns", result.FollowUpTurns);
        timeline.Set("response_chars", result.ResponseText.Length);
    }

    /// <summary>
    /// Asks the question, then shows and speaks the answer. With a provider that streams, the
    /// answer appears in the panel and is spoken sentence by sentence while it is still
    /// arriving; highlights are drawn once the guidance block at the end has arrived. With one
    /// that does not, the whole answer is spoken once it is in.
    /// </summary>
    /// <param name="walkthrough">Set when this is one step of a walkthrough.</param>
    /// <param name="panelNote">Shown above the provider details in the panel.</param>
    /// <param name="onGuidanceShown">Called with the targets once they are drawn, even if none were.</param>
    /// <returns>The result, or null when Gander AI is shutting down.</returns>
    private async Task<VisionResult?> AskAndRespondAsync(
        IBuddyActivity activity,
        string question,
        CapturedFrame frame,
        TurnTimeline timeline,
        string what,
        Stopwatch elapsed,
        CancellationToken cancellationToken,
        WalkthroughContext? walkthrough = null,
        string? panelNote = null,
        Action<IReadOnlyList<VisionTarget>>? onGuidanceShown = null,
        bool speak = true)
    {
        // Wake the application's accessibility tree now, while the model is thinking, so the
        // highlight can snap to real control bounds when the answer arrives.
        _uiElements.Prime(frame.ForegroundWindow.WindowHandle);

        StreamingSpeech? speech = speak ? CreateStreamingSpeech(activity, cancellationToken) : null;
        SpeakableTextFilter filter = new();
        StringBuilder shown = new();

        void OnTextDelta(string delta)
        {
            string visible = filter.Append(delta);
            if (visible.Length == 0)
            {
                return;
            }

            // Invoke rather than BeginInvoke, so the panel and the buddy's state change in the
            // order the text arrived. Runs inline when already on the UI thread, as it is here.
            Dispatcher.Invoke(() =>
            {
                shown.Append(visible);
                if (!_isShuttingDown)
                {
                    _responsePanel.ShowPartialAnswer(shown.ToString());
                }
            });
            speech?.Add(visible);
        }

        VisionResult result;
        try
        {
            result = await _visionService.AnalyzeAsync(
                question,
                frame,
                requestTargets: true,
                cancellationToken,
                OnTextDelta,
                walkthrough);
        }
        catch
        {
            // Stops what is being said and drops the rest; nothing is said twice.
            if (speech is not null)
            {
                await speech.StopAsync();
            }

            throw;
        }

        RecordResult(timeline, result);

        if (_isShuttingDown)
        {
            if (speech is not null)
            {
                await speech.StopAsync();
            }

            return null;
        }

        Console.WriteLine($"{what} completed in {elapsed.Elapsed.TotalSeconds:F1} seconds.");
        Console.WriteLine(DescribeResult(result));
        Console.WriteLine("Vision response: (shown in the terminal only, never logged)");
        FileLog.WriteConsoleOnly(result.ResponseText);
        _responsePanel.ShowAnswer(
            result.ResponseText,
            panelNote is null ? DescribeResult(result) : $"{panelNote}{Environment.NewLine}{DescribeResult(result)}");

        IReadOnlyList<VisionTarget> drawn = await ShowGuidance(activity, frame, result, persistent: walkthrough is not null);
        timeline.Mark(TurnStage.GuidanceShown);
        onGuidanceShown?.Invoke(drawn);

        if (!speak)
        {
            return result;
        }

        if (speech is null)
        {
            await SpeakResponseAsync(activity, result, cancellationToken);
            return result;
        }

        // Nothing streamed (a provider that does not stream yet, or the older all-JSON reply):
        // speak the parsed answer, still sentence by sentence.
        speech.Add(filter.HasEmitted ? filter.Flush() : result.ResponseText);
        speech.Complete();
        await speech.Completion;
        return result;
    }

    /// <summary>
    /// Streaming speech for one answer, or null to speak the whole answer at the end instead:
    /// when there is no synthesiser, or GANDER_STREAMING_SPEECH is "off".
    /// </summary>
    private StreamingSpeech? CreateStreamingSpeech(IBuddyActivity activity, CancellationToken cancellationToken)
    {
        if (_speechServices.Synthesizer is not { } synthesizer
            || string.Equals(
                EnvironmentVariables.Read("GANDER_STREAMING_SPEECH"),
                "off",
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new StreamingSpeech(
            synthesizer,
            cancellationToken,
            onFirstSentence: () => Dispatcher.Invoke(() => activity.SetState(BuddyState.Responding)));
    }

    /// <summary>
    /// Speaks the answer, if this machine can. A missing synthesiser is not an error: the text
    /// has already been written to the console.
    /// </summary>
    private async Task SpeakResponseAsync(
        IBuddyActivity activity,
        VisionResult result,
        CancellationToken cancellationToken)
    {
        if (_speechServices.Synthesizer is not { } synthesizer)
        {
            return;
        }

        string spoken = SpokenResponseFormatter.Format(result.ResponseText);
        if (spoken.Length == 0)
        {
            return;
        }

        activity.SetState(BuddyState.Responding);
        await synthesizer.SpeakAsync(spoken, cancellationToken);
    }

    /// <summary>Waits briefly for a cancelled turn to let go of the buddy.</summary>
    private async Task<bool> WaitUntilIdleAsync()
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            if (_walkthrough is null && _visionCancellationSource is null)
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    /// <summary>
    /// Leads the user through a task one step at a time: highlight a control, wait for them to
    /// use it, look at the screen again. Runs inside the turn that asked for it, so it owns the
    /// buddy and the turn's cancellation for its whole length.
    /// </summary>
    /// <returns>The outcome to record against the turn.</returns>
    private async Task<string> RunWalkthroughAsync(
        IBuddyActivity activity,
        string goal,
        WalkthroughKind kind,
        Stopwatch elapsed,
        CancellationToken cancellationToken)
    {
        bool acting = kind == WalkthroughKind.Act;
        Console.WriteLine(acting ? "Task started: Gander AI will propose each action for approval." : "Walkthrough started.");
        WalkthroughHost host = new(this, activity, acting);
        _walkthrough = host;

        try
        {
            WalkthroughOutcome outcome = await WalkthroughRunner.RunAsync(
                goal,
                host,
                cancellationToken,
                acting: acting);
            Console.WriteLine(
                $"Walkthrough ended ({outcome}) after {host.StepsShown} step(s), "
                + $"{host.ActionsTaken.Count} action(s) performed, "
                + $"in {elapsed.Elapsed.TotalSeconds:F1} seconds.");
            if (host.ActionsTaken.Count > 0)
            {
                // What was done names on-screen controls, so it stays out of the log file.
                FileLog.WriteConsoleOnly("Actions performed: " + string.Join("; ", host.ActionsTaken));
            }

            // Completed and Stuck end on the model's own sentence, already shown and spoken.
            string? closing = outcome switch
            {
                WalkthroughOutcome.Repeating =>
                    "I gave the same step three times in a row, so I've stopped: the screen isn't "
                    + "changing the way I expected. Ask again if you'd like to carry on from here.",
                WalkthroughOutcome.StepLimit =>
                    $"That's {WalkthroughRunner.DefaultMaximumSteps} steps, the most one walkthrough "
                    + "takes. Ask again to carry on from here.",
                _ => null
            };

            if (closing is not null && !_isShuttingDown)
            {
                _responsePanel.ShowAnswer(closing, "walkthrough stopped");
            }

            return (acting ? "task_" : "walkthrough_") + outcome.ToString().ToLowerInvariant();
        }
        finally
        {
            _walkthrough = null;

            // Walkthrough highlights do not fade on their own, so they must not outlive it.
            if (!_isShuttingDown)
            {
                _guidanceOverlay.HideGuidance();
            }
        }
    }

    /// <summary>
    /// What a walkthrough needs from the window: one step captured, asked, shown and spoken,
    /// then the wait for the user to act on it.
    /// </summary>
    private sealed class WalkthroughHost(MainWindow owner, IBuddyActivity activity, bool acting) : IWalkthroughHost
    {
        private TaskCompletionSource? _advance;
        private Task? _click;
        private CancellationTokenSource? _clickWatch;
        private CapturedFrame? _frame;
        private IReadOnlyList<PhysicalScreenBounds> _onScreen = [];
        private uint _processAtTarget;
        private VisionResult? _lastResult;

        /// <summary>What the user typed during the task, sent with every later step.</summary>
        private readonly List<string> _messages = [];

        /// <summary>Completes when the user types something, which ends the current wait.</summary>
        private TaskCompletionSource _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal int StepsShown { get; private set; }

        /// <summary>
        /// Something the user typed while the task runs: an answer to its question or a
        /// correction. Any action on offer is dropped, not performed, and the next step is
        /// worked out with the message.
        /// </summary>
        internal void Reply(string message)
        {
            _messages.Add(message.Trim());
            Console.WriteLine("Walkthrough: your message goes with the next step.");
            _reply.TrySetResult();
        }

        /// <summary>
        /// Set by "Approve all": later ordinary actions in this task go ahead without asking.
        /// Lasts only as long as this host, which is one task.
        /// </summary>
        private bool _approveAll;

        /// <summary>Approves the action on offer and every later ordinary one in this task.</summary>
        internal void ApproveAll()
        {
            if (_advance is null)
            {
                Console.WriteLine("Walkthrough: nothing to approve yet; Approve all ignored.");
                return;
            }

            _approveAll = true;
            Console.WriteLine("Task: ordinary actions approved for the rest of this task.");
            Advance();
        }

        /// <summary>What Gander AI did, in order. In memory only.</summary>
        internal List<string> ActionsTaken { get; } = [];

        /// <summary>
        /// The Explain shortcut or the Approve button: the user has done the step, or, while an
        /// action is offered, approves it.
        /// </summary>
        internal void Advance()
        {
            if (_advance is { } advance)
            {
                Console.WriteLine("Walkthrough: going ahead at your request.");
                advance.TrySetResult();
            }
            else
            {
                Console.WriteLine("Walkthrough: still working out the next step; shortcut ignored.");
            }
        }

        public async Task<WalkthroughStep> RunStepAsync(
            WalkthroughContext context,
            CancellationToken cancellationToken)
        {
            int number = context.CompletedSteps.Count + 1;

            // A message typed from here on ends this step's wait; earlier ones are in the context.
            _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_messages.Count > 0)
            {
                context = context with { UserMessages = [.. _messages] };
            }

            TurnTimeline timeline = owner.BeginTimeline("walkthrough_step");
            timeline.Set("step", number);
            Stopwatch elapsed = Stopwatch.StartNew();
            string outcome = "failed";

            try
            {
                owner._guidanceOverlay.HideGuidance();
                activity.SetState(BuddyState.Thinking);
                CapturedFrame frame = owner._screenCaptureService.CaptureMonitorContainingCursor();
                timeline.Mark(TurnStage.CaptureDone);

                HotkeyConfiguration keys = HotkeyConfiguration.FromEnvironment();
                string note = acting
                    ? $"Step {number} of up to {WalkthroughRunner.DefaultMaximumSteps}. "
                        + $"Type below to tell it something; {keys.Stop.DisplayName} stops."
                    : $"Walkthrough step {number} of up to {WalkthroughRunner.DefaultMaximumSteps}: "
                        + $"click the highlight, or press {keys.Vision.DisplayName} once you've done it. "
                        + $"{keys.Stop.DisplayName} stops.";

                VisionResult result = await owner.AskAndRespondAsync(
                        activity,
                        context.Goal,
                        frame,
                        timeline,
                        $"Walkthrough step {number}",
                        elapsed,
                        cancellationToken,
                        context,
                        note,
                        targets => WatchFor(frame, targets, cancellationToken),
                        // A task's steps are shown, not spoken: the panel already says what will
                        // happen, and speaking each sentence held up the approval by seconds.
                        speak: !acting)
                    ?? throw new OperationCanceledException("Gander AI is shutting down.");
                _lastResult = result;

                GuidanceStatus status = result.Status ?? GuidanceStatus.Step;
                if (status != GuidanceStatus.Step)
                {
                    owner._responsePanel.ShowAnswer(
                        result.ResponseText,
                        status == GuidanceStatus.Done ? "walkthrough finished" : "walkthrough stopped");

                    // How a task ended is still worth hearing.
                    if (acting)
                    {
                        await owner.SpeakResponseAsync(activity, result, cancellationToken);
                    }
                }

                StepsShown = number;
                outcome = status.ToString().ToLowerInvariant();
                return new WalkthroughStep(
                    result.ResponseText,
                    result.Targets ?? [],
                    status,
                    acting ? result.Action : null);
            }
            catch (OperationCanceledException)
            {
                outcome = "cancelled";
                throw;
            }
            finally
            {
                timeline.Complete(outcome);
            }
        }

        public async Task WaitForUserAsync(WalkthroughStep step, CancellationToken cancellationToken)
        {
            if (!acting)
            {
                await WaitForUserToActAsync(cancellationToken);
                return;
            }

            switch (step.Action)
            {
                case { Kind: ActionKind.Wait }:
                    // Still loading: look again shortly, unless the user says something first.
                    Console.WriteLine("Task: waiting for the screen to finish changing.");
                    StopWatching();
                    owner._guidanceOverlay.HideGuidance();
                    await Task.WhenAny(Task.Delay(TaskWaitPause, cancellationToken), _reply.Task);
                    cancellationToken.ThrowIfCancellationRequested();
                    return;

                case { } action:
                    await ActAsync(step, action, cancellationToken);
                    return;

                default:
                    // The model needs the user: to answer a question or do the step. Until now
                    // this waited in silence, which looked like the task had hung.
                    await YourTurnAsync(step, cancellationToken);
                    return;
            }
        }

        private async Task YourTurnAsync(WalkthroughStep step, CancellationToken cancellationToken)
        {
            Console.WriteLine(
                $"Task: step {StepsShown} needs you ({step.Targets.Count} highlighted); waiting for you to act or reply.");
            HotkeyConfiguration keys = HotkeyConfiguration.FromEnvironment();
            owner._responsePanel.ShowAnswer(
                step.Instruction,
                $"Your turn: do this and press {keys.Vision.DisplayName}, or type your answer below. "
                + $"{keys.Stop.DisplayName} stops.");

            if (_lastResult is { } result)
            {
                await owner.SpeakResponseAsync(activity, result, cancellationToken);
            }

            await WaitForUserToActAsync(cancellationToken);
        }

        /// <summary>
        /// Offers the proposed action for approval and performs it once approved. Whatever
        /// cannot be done safely is handed back to the user instead, with the reason.
        /// </summary>
        private async Task ActAsync(WalkthroughStep step, ProposedAction action, CancellationToken cancellationToken)
        {
            HotkeyConfiguration keys = HotkeyConfiguration.FromEnvironment();
            ActionAssessment verdict = ActionSafety.Assess(action, step.Instruction, step.Targets);

            if (!verdict.Allowed)
            {
                Console.WriteLine("Task: a proposed action was refused by Gander AI's safety rules.");
                await HandBackAsync(step, $"I won't do that myself: {verdict.Reason}.", keys, cancellationToken);
                return;
            }

            // Windows silently drops input sent to an administrator's window from a standard
            // process, so say so now rather than ask for approval and then do nothing.
            uint targetProcess = action.Kind == ActionKind.Key
                ? InputInjector.ProcessOfWindow(_frame?.ForegroundWindow.WindowHandle ?? 0)
                : _processAtTarget;
            if (InputInjector.IsBlockedByElevation(targetProcess))
            {
                Console.WriteLine("Task: the target runs as administrator; step handed back to the user.");
                await HandBackAsync(
                    step,
                    "That window is running as administrator, and Windows does not let Gander AI send it "
                    + "clicks or keys unless Gander AI is also run as administrator.",
                    keys,
                    cancellationToken);
                return;
            }

            string label = step.Targets.FirstOrDefault()?.Label is { Length: > 0 } named ? $"\"{named}\"" : "the highlighted control";
            string what = action.Kind switch
            {
                ActionKind.Click => $"click {label}",
                ActionKind.Type => $"type \"{action.Text}\" into {label}",
                ActionKind.Scroll => $"scroll {(action.ScrollNotches > 0 ? "down" : "up")} {Math.Abs(action.ScrollNotches)} notch(es) over {label}",
                ActionKind.RightClick => $"right-click {label}",
                _ => $"press {verdict.Keys!.DisplayName}"
            };

            activity.SetState(BuddyState.Guiding);

            // Under "Approve all", ordinary actions go ahead after a short pause that shows what
            // is about to happen and leaves time to stop it. Anything with a warning still asks.
            if (_approveAll && !verdict.Risky)
            {
                StopWatching();
                owner._responsePanel.ShowAutoApproved(what, keys.Stop.DisplayName);
                await Task.WhenAny(Task.Delay(AutoApprovedPause, cancellationToken), _reply.Task);
                cancellationToken.ThrowIfCancellationRequested();
                if (_reply.Task.IsCompleted)
                {
                    Console.WriteLine("Task: you typed a message, so the action was not performed.");
                    return;
                }
            }
            else
            {
                owner._responsePanel.OfferApproval(
                    what,
                    verdict.Risky ? $"Careful: {verdict.Reason}. Check before approving. " : null,
                    keys.Vision.DisplayName,
                    keys.Stop.DisplayName,
                    offerApproveAll: !_approveAll);

                TaskCompletionSource approve = _advance ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task userClicked = _click ?? Task.Delay(Timeout.Infinite, cancellationToken);
                Task answered;
                try
                {
                    answered = await Task.WhenAny(userClicked, approve.Task, _reply.Task).WaitAsync(cancellationToken);
                }
                finally
                {
                    owner._responsePanel.WithdrawApproval();
                    StopWatching();
                }

                if (answered == userClicked)
                {
                    // They did it themselves, which is just as good.
                    await SettleAsync(cancellationToken);
                    return;
                }

                if (answered == _reply.Task)
                {
                    Console.WriteLine("Task: you typed a message, so the action was not performed.");
                    return;
                }
            }

            if (!await InputInjector.WaitForModifiersReleasedAsync(cancellationToken))
            {
                await HandBackAsync(step, "I didn't do it, because Ctrl, Alt, Shift or Win was still held down.", keys, cancellationToken);
                return;
            }

            if (action.Kind is ActionKind.Click or ActionKind.RightClick or ActionKind.Type or ActionKind.Scroll && _onScreen.Count == 0)
            {
                await HandBackAsync(step, "I didn't do it, because nothing was highlighted.", keys, cancellationToken);
                return;
            }

            owner._guidanceOverlay.HideGuidance();
            nint window = _frame?.ForegroundWindow.WindowHandle ?? 0;
            string? problem = action.Kind switch
            {
                ActionKind.Click => InputInjector.Click(Centre(_onScreen[0]), _processAtTarget),
                ActionKind.RightClick => InputInjector.Click(Centre(_onScreen[0]), _processAtTarget, right: true),
                ActionKind.Type => InputInjector.TypeInto(Centre(_onScreen[0]), _processAtTarget, action.Text!),
                ActionKind.Scroll => InputInjector.Scroll(Centre(_onScreen[0]), _processAtTarget, action.ScrollNotches),
                _ => InputInjector.Press(verdict.Keys!, window)
            };

            if (problem is not null)
            {
                // The reasons are fixed phrases, not screen content, so they are safe to log.
                Console.WriteLine($"Task: an approved action was not performed ({problem}); handed back to the user.");
                await HandBackAsync(step, $"I didn't {what}: {problem}.", keys, cancellationToken);
                return;
            }

            ActionsTaken.Add(what);
            Console.WriteLine($"Task: performed approved action {ActionsTaken.Count} ({action.Kind}).");
            await SettleAsync(cancellationToken);
        }

        /// <summary>Leaves the step to the user, saying why, and waits for them as in a walkthrough.</summary>
        private async Task HandBackAsync(
            WalkthroughStep step,
            string reason,
            HotkeyConfiguration keys,
            CancellationToken cancellationToken)
        {
            owner._responsePanel.ShowAnswer(
                step.Instruction,
                $"{reason} Do it yourself and press {keys.Vision.DisplayName}, or {keys.Stop.DisplayName} to stop.");
            await WaitForUserToActAsync(cancellationToken);
        }

        private static PhysicalScreenPoint Centre(PhysicalScreenBounds bounds) =>
            new(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));

        private void StopWatching()
        {
            _clickWatch?.Cancel();
            _clickWatch?.Dispose();
            _clickWatch = null;
            _click = null;
            _advance = null;
        }

        private async Task SettleAsync(CancellationToken cancellationToken)
        {
            owner._guidanceOverlay.HideGuidance();
            await Task.Delay(WalkthroughSettleDelay, cancellationToken);
        }

        private async Task WaitForUserToActAsync(CancellationToken cancellationToken)
        {
            activity.SetState(BuddyState.Guiding);
            TaskCompletionSource advance = _advance ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task click = _click ?? Task.Delay(Timeout.Infinite, cancellationToken);

            try
            {
                await Task.WhenAny(click, advance.Task, _reply.Task).WaitAsync(cancellationToken);
            }
            finally
            {
                StopWatching();
            }

            await SettleAsync(cancellationToken);
        }

        /// <summary>
        /// Starts listening for the user acting on the step, as soon as it is drawn: they may
        /// click while it is still being spoken.
        /// </summary>
        private void WatchFor(CapturedFrame frame, IReadOnlyList<VisionTarget> targets, CancellationToken cancellationToken)
        {
            _advance = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            List<PhysicalScreenBounds> onScreen =
                [.. targets.Select(t => OverlayGeometry.ToScreenBounds(t.Bounds, frame.Monitor.Bounds))];
            _frame = frame;
            _onScreen = onScreen;

            // What is under the first target now, while it is shown, for the click to check
            // against later. Falls back to the application in front if that cannot be read.
            uint underTarget = onScreen.Count > 0 ? InputInjector.ProcessAt(Centre(onScreen[0])) : 0;
            _processAtTarget = underTarget != 0 && underTarget != (uint)Environment.ProcessId
                ? underTarget
                : InputInjector.ProcessOfWindow(frame.ForegroundWindow.WindowHandle);
            if (onScreen.Count == 0)
            {
                return;
            }

            owner._responsePanel.MoveOutOfTheWayOf(onScreen);
            _clickWatch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _click = WatchForClickAsync(new ClickDetector(onScreen), _clickWatch.Token);
        }

        private static async Task WatchForClickAsync(ClickDetector detector, CancellationToken cancellationToken)
        {
            while (true)
            {
                if (NativeMethods.GetCursorPos(out NativeMethods.NativePoint cursor)
                    && detector.Observe(
                        NativeMethods.IsPrimaryMouseButtonDown(),
                        new PhysicalScreenPoint(cursor.X, cursor.Y)))
                {
                    Console.WriteLine("Walkthrough: the highlighted control was clicked.");
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(15), cancellationToken);
            }
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        Cleanup();
    }

    private void Cleanup()
    {
        if (_cleanupComplete)
        {
            return;
        }

        _cleanupComplete = true;
        _isShuttingDown = true;
        _visionCancellationSource?.Cancel();
        _speechServices.Synthesizer?.Cancel();
        _guidanceOverlay.HideGuidance();
        _guidanceOverlay.Close();
        _responsePanel.Dismiss();
        _responsePanel.Close();
        _trayIcon?.Dispose();

        Closed -= MainWindow_Closed;
        SourceInitialized -= MainWindow_SourceInitialized;
        _cursorTrackingTimer.Stop();
        _cursorTrackingTimer.Tick -= CursorTrackingTimer_Tick;
        _buddyStateManager.StateChanged -= BuddyStateManager_StateChanged;
        ResetStateVisuals();

        if (_hotkeyService is null)
        {
            return;
        }

        _hotkeyService.ActivationHotkeyPressed -= HotkeyService_ActivationHotkeyPressed;
        _hotkeyService.CaptureHotkeyPressed -= HotkeyService_CaptureHotkeyPressed;
        _hotkeyService.VisionHotkeyPressed -= HotkeyService_VisionHotkeyPressed;
        _hotkeyService.QuitHotkeyPressed -= HotkeyService_QuitHotkeyPressed;
        _hotkeyService.TypeHotkeyPressed -= HotkeyService_TypeHotkeyPressed;
        _hotkeyService.SettingsHotkeyPressed -= HotkeyService_SettingsHotkeyPressed;
        _responsePanel.QuestionSubmitted -= ResponsePanel_QuestionSubmitted;
        _responsePanel.CancelRequested -= ResponsePanel_CancelRequested;

        try
        {
            _hotkeyService.Dispose();
        }
        catch (Win32Exception exception)
        {
            Debug.WriteLine($"Gander AI hotkey cleanup failed: {exception}");
        }
        finally
        {
            _hotkeyService = null;
        }
    }
}
