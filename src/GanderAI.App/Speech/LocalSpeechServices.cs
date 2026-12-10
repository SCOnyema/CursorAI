using System.Diagnostics;
using System.IO;
using GanderAI.App.Configuration;

namespace GanderAI.App.Speech;

/// <summary>
/// Creates the local speech engines, treating absence as a degraded mode rather than a failure.
/// </summary>
/// <remarks>
/// Speech depends on machine state Gander AI does not control: an installed recognition language,
/// a working microphone, an output device. Any of those can be missing. The hotkey conflict that
/// killed this application at startup was the same shape of mistake, so neither engine is
/// allowed to prevent Gander AI from running: vision by hotkey keeps working without voice.
/// </remarks>
public sealed class LocalSpeechServices : IDisposable
{
    private bool _isDisposed;

    private LocalSpeechServices(
        ISpeechRecognizer? recognizer,
        ISpeechSynthesizer? synthesizer,
        IReadOnlyList<string> unavailable)
    {
        Recognizer = recognizer;
        Synthesizer = synthesizer;
        Unavailable = unavailable;
    }

    /// <summary>Null when speech recognition is unavailable on this machine.</summary>
    public ISpeechRecognizer? Recognizer { get; }

    /// <summary>Null when speech synthesis is unavailable on this machine.</summary>
    public ISpeechSynthesizer? Synthesizer { get; }

    /// <summary>Reasons any engine is unavailable, for reporting at startup.</summary>
    public IReadOnlyList<string> Unavailable { get; }

    public bool CanListen => Recognizer is not null;

    public bool CanSpeak => Synthesizer is not null;

    public static LocalSpeechServices Create()
    {
        List<string> unavailable = [];
        ISpeechRecognizer? recognizer = CreateRecognizer(unavailable);
        ISpeechSynthesizer? synthesizer = CreateSynthesizer(unavailable);

        return new LocalSpeechServices(recognizer, synthesizer, unavailable);
    }

    /// <summary>
    /// Prefers Whisper and falls back to the legacy Windows recognizer.
    /// </summary>
    /// <remarks>
    /// The fallback is not a nicety. A Whisper model is hundreds of megabytes and is never
    /// downloaded automatically, so a fresh install has no model: without this, voice input
    /// would simply be dead until someone fetched one. The legacy engine mishears badly but it
    /// is present on every Windows machine, so it is a usable floor rather than a silence.
    /// </remarks>
    private static ISpeechRecognizer? CreateRecognizer(List<string> unavailable)
    {
        string configured = WhisperModelLocator.ResolveModelName(
            AppConfiguration.Resolve(
                WhisperModelLocator.ModelEnvironmentVariable,
                static _ => null));
        string modelPath = WhisperModelLocator.ResolveModelPath(
            configured, WhisperModelLocator.ModelDirectory);

        if (!File.Exists(modelPath))
        {
            unavailable.Add(WhisperModelLocator.DescribeMissingModel(modelPath));
            return TryCreate(
                static () => new WindowsSpeechRecognizer(), "Speech recognition", unavailable);
        }

        ISpeechRecognizer? whisper = TryCreate(
            () => new WhisperSpeechRecognizer(modelPath), "Whisper recognition", unavailable);

        return whisper ?? TryCreate(
            static () => new WindowsSpeechRecognizer(), "Speech recognition", unavailable);
    }

    /// <summary>
    /// Prefers Piper and falls back to the built-in Windows voice.
    /// </summary>
    /// <remarks>
    /// Piper is not bundled, so a fresh install has no binary and no voice; without the
    /// fallback, spoken answers would simply stop working. The Windows voice sounds robotic but
    /// is present everywhere, which makes it a floor rather than a silence - the same reasoning
    /// as the legacy recognizer.
    /// </remarks>
    private static ISpeechSynthesizer? CreateSynthesizer(List<string> unavailable)
    {
        string exe = PiperVoiceLocator.ResolveExecutablePath(
            AppConfiguration.Resolve(PiperVoiceLocator.ExecutableEnvironmentVariable, static _ => null),
            PiperVoiceLocator.DefaultDirectory);
        string voice = PiperVoiceLocator.ResolveVoicePath(
            AppConfiguration.Resolve(PiperVoiceLocator.VoiceEnvironmentVariable, static _ => null),
            PiperVoiceLocator.DefaultDirectory);

        if (!File.Exists(exe) || !File.Exists(voice))
        {
            unavailable.Add(PiperVoiceLocator.DescribeMissing(exe, voice));
            return TryCreate(
                static () => new WindowsSpeechSynthesizer(), "Speech synthesis", unavailable);
        }

        ISpeechSynthesizer? piper = TryCreate(
            () => new PiperSpeechSynthesizer(exe, voice), "Piper synthesis", unavailable);

        return piper ?? TryCreate(
            static () => new WindowsSpeechSynthesizer(), "Speech synthesis", unavailable);
    }

    private static T? TryCreate<T>(Func<T> create, string role, List<string> unavailable)
        where T : class
    {
        try
        {
            return create();
        }
        catch (Exception exception)
        {
            // Deliberately broad: System.Speech surfaces missing engines, absent audio devices
            // and COM registration problems as several unrelated exception types, and none of
            // them is a reason to stop the application.
            unavailable.Add($"{role}: {exception.Message}");
            Debug.WriteLine($"{role} unavailable: {exception}");
            return null;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Recognizer?.Dispose();
        Synthesizer?.Dispose();
    }
}
