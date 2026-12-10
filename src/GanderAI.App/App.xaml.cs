using GanderAI.App.Configuration;
using System.Windows;
using GanderAI.App.Diagnostics;
using GanderAI.App.Input;
using GanderAI.App.Speech;
using GanderAI.App.State;
using GanderAI.App.Vision;

namespace GanderAI.App;

public partial class App : Application
{
    /// <summary>
    /// Session-scoped, so one signed-in user cannot start two Gander AI processes. Two instances
    /// fight over the same global hotkeys, and the loser reports them as owned by "another
    /// application" - true, but deeply confusing when that application is itself.
    /// </summary>
    private const string SingleInstanceMutexName = @"Local\GanderAI.App.SingleInstance";

    /// <summary>The same mutex under the pre-rename name, held by a running CursorAI.</summary>
    private const string LegacySingleInstanceMutexName = @"Local\CursorAI.App.SingleInstance";

    private const int DuplicateInstanceExitCode = 2;

    private readonly Mutex _singleInstanceMutex;
    private readonly SwitchingVisionProvider _visionProvider;

    public App()
    {
        DevelopmentConsole.TryAttachToParent();

        // A CursorAI from before the rename would fight over the same hotkeys, and holds files
        // in the folder about to be moved.
        if (Mutex.TryOpenExisting(LegacySingleInstanceMutexName, out Mutex? legacyInstance))
        {
            legacyInstance.Dispose();
            Console.Error.WriteLine(
                "CursorAI, the previous name of Gander AI, is still running. Quit it "
                + $"(default {HotkeyConfiguration.DefaultQuit}) and start Gander AI again.");
            Environment.Exit(DuplicateInstanceExitCode);
        }

        // Before logging starts, because the log lives in the folder being moved.
        IReadOnlyList<string> migration = AppDataFolder.MigrateFromLegacy();

        // Started before anything else can fail, so a startup failure is still recorded.
        FileLog.Start();
        foreach (string line in migration)
        {
            Console.WriteLine(line);
        }

        // Checked before anything is constructed, so a duplicate launch never grabs the
        // microphone or a provider transport on its way out.
        _singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            SingleInstanceMutexName,
            out bool isOnlyInstance);
        if (!isOnlyInstance)
        {
            Console.Error.WriteLine(
                "Gander AI is already running. Use the quit shortcut on the running instance "
                + $"(default {HotkeyConfiguration.DefaultQuit}) instead of starting a second one.");
            Environment.Exit(DuplicateInstanceExitCode);
        }

        try
        {
            _visionProvider = VisionProviderFactory.CreateSwitching();
        }
        catch (InvalidOperationException exception)
        {
            // A misconfigured provider means we do not know which vendor would receive
            // screenshots, so this must fail rather than fall back. Print the reason plainly
            // first: the raw unhandled exception is unreadable, and invisible from Explorer.
            Console.Error.WriteLine("Gander AI cannot start.");
            Console.Error.WriteLine(exception.Message);
            throw;
        }

        VisionService = new VisionService(_visionProvider);
        Console.WriteLine($"Vision provider: {_visionProvider.Description}");
        WarmUpProviderInBackground();

        SpeechServices = LocalSpeechServices.Create();
        ReportSpeechAvailability();
        WarmUpSpeechInBackground();
    }

    public BuddyStateManager BuddyStateManager { get; } = new();

    public VisionService VisionService { get; }

    public LocalSpeechServices SpeechServices { get; }

    /// <summary>
    /// Applies a provider chosen in settings now rather than on the next question, so the
    /// panel names the right vendor and a provider that cannot be built is reported at once.
    /// </summary>
    /// <returns>True when the provider changed.</returns>
    public bool ApplyProviderSelection()
    {
        bool changed = _visionProvider.Refresh();
        if (changed)
        {
            Console.WriteLine($"Vision provider: {_visionProvider.Description}");
            WarmUpProviderInBackground();
        }

        return changed;
    }

    /// <summary>
    /// Local setup only, off the UI thread. A failure here is never fatal: the same work simply
    /// happens on the first question instead.
    /// </summary>
    private void WarmUpProviderInBackground()
    {
        _ = Task.Run(() =>
        {
            try
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                _visionProvider.WarmUp();
                Console.WriteLine(
                    $"Vision provider warmed up in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Provider warm-up skipped: {exception.GetType().Name}: {exception.Message}");
            }
        });
    }

    /// <summary>
    /// Starts the speech engine ahead of the first answer. Local only; a failure just means the
    /// first answer starts it instead.
    /// </summary>
    private void WarmUpSpeechInBackground()
    {
        if (SpeechServices.Synthesizer is not { } synthesizer)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                synthesizer.WarmUp();
                Console.WriteLine(
                    $"Speech output warmed up in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Speech warm-up skipped: {exception.GetType().Name}: {exception.Message}");
            }
        });
    }

    /// <summary>
    /// Short provider name for the panel, so the user can see where their screen is going.
    /// </summary>
    public string ProviderDisplayName =>
        _visionProvider.Description.Split('(')[0].Trim() is { Length: > 0 } name
            ? name
            : "the vision provider";

    /// <summary>
    /// Says plainly what voice can and cannot do on this machine. Silence here would leave a
    /// missing microphone looking like a broken feature.
    /// </summary>
    private void ReportSpeechAvailability()
    {
        if (SpeechServices.Recognizer is { } recognizer)
        {
            Console.WriteLine($"Speech input: {recognizer.Description}");
        }

        if (SpeechServices.Synthesizer is { } synthesizer)
        {
            Console.WriteLine($"Speech output: {synthesizer.Description}");
        }

        foreach (string reason in SpeechServices.Unavailable)
        {
            Console.Error.WriteLine($"Voice unavailable - {reason}");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        FileLog.Stop();
        SpeechServices.Dispose();
        _visionProvider.Dispose();
        _singleInstanceMutex.Dispose();
        base.OnExit(e);
    }
}
