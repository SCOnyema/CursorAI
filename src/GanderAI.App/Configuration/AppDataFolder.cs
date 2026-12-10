using System.IO;
namespace GanderAI.App.Configuration;

/// <summary>
/// Where Gander AI keeps its per-user data: settings, logs, speech models and the Whisper
/// runtime. One definition, so a rename cannot leave one of them behind.
/// </summary>
/// <remarks>
/// The application was called CursorAI until 2026-12, and kept its data in
/// %LOCALAPPDATA%\CursorAI. <see cref="MigrateFromLegacy()"/> moves that folder across on first
/// run. Stored API keys are DPAPI blobs at CurrentUser scope with no entropy, which are bound
/// to the Windows account rather than to a path, so they still decrypt after the move.
/// </remarks>
internal static class AppDataFolder
{
    internal const string FolderName = "GanderAI";

    internal const string LegacyFolderName = "CursorAI";

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>%LOCALAPPDATA%\GanderAI.</summary>
    internal static string Root => Path.Combine(LocalAppData, FolderName);

    /// <summary>%LOCALAPPDATA%\CursorAI, the folder used before the rename.</summary>
    internal static string LegacyRoot => Path.Combine(LocalAppData, LegacyFolderName);

    /// <summary>Moves the pre-rename folder into place. Never throws.</summary>
    /// <returns>What happened, for the log; empty when there was nothing to move.</returns>
    internal static IReadOnlyList<string> MigrateFromLegacy() => MigrateFromLegacy(LegacyRoot, Root);

    /// <summary>
    /// Moves everything in <paramref name="legacy"/> into <paramref name="current"/>. When the
    /// new folder does not exist yet the whole folder is renamed in one step. Otherwise each
    /// entry is moved across, and anything the new folder already has is kept there and left
    /// in the old folder rather than overwritten, since it was written by Gander AI itself.
    /// </summary>
    internal static IReadOnlyList<string> MigrateFromLegacy(string legacy, string current)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(legacy);
        ArgumentException.ThrowIfNullOrWhiteSpace(current);

        List<string> messages = [];
        if (!Directory.Exists(legacy))
        {
            return messages;
        }

        if (!Directory.Exists(current))
        {
            try
            {
                Directory.Move(legacy, current);
                messages.Add($"Moved Gander AI's data from {legacy} to {current}.");
                return messages;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Usually one file held open. Move what can be moved, one entry at a time.
                messages.Add($"Could not move {legacy} in one step ({exception.GetType().Name}); moving its contents one by one.");
            }
        }

        int moved = 0;
        List<string> kept = [];
        List<string> failed = [];
        try
        {
            Directory.CreateDirectory(current);
            Merge(legacy, current, ref moved, kept, failed);
            TryDeleteEmpty(legacy);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            failed.Add($"{legacy} ({exception.GetType().Name})");
        }

        messages.Add($"Moved {moved} item(s) from {legacy} to {current}.");
        if (kept.Count > 0)
        {
            messages.Add($"Left in {legacy} because {current} already has them: {string.Join(", ", kept)}.");
        }

        if (failed.Count > 0)
        {
            messages.Add($"Could not move, will retry next start: {string.Join(", ", failed)}.");
        }

        return messages;
    }

    private static void Merge(string from, string to, ref int moved, List<string> kept, List<string> failed)
    {
        foreach (string file in Directory.EnumerateFiles(from).ToList())
        {
            string target = Path.Combine(to, Path.GetFileName(file));
            if (File.Exists(target) || Directory.Exists(target))
            {
                kept.Add(Path.GetFileName(file));
                continue;
            }

            try
            {
                File.Move(file, target);
                moved++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failed.Add($"{Path.GetFileName(file)} ({exception.GetType().Name})");
            }
        }

        foreach (string directory in Directory.EnumerateDirectories(from).ToList())
        {
            string target = Path.Combine(to, Path.GetFileName(directory));
            if (File.Exists(target))
            {
                kept.Add(Path.GetFileName(directory));
                continue;
            }

            if (!Directory.Exists(target))
            {
                try
                {
                    Directory.Move(directory, target);
                    moved++;
                    continue;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Fall through and move what it holds instead.
                    Directory.CreateDirectory(target);
                }
            }

            Merge(directory, target, ref moved, kept, failed);
            TryDeleteEmpty(directory);
        }
    }

    private static void TryDeleteEmpty(string directory)
    {
        try
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Left behind; harmless, and retried next start.
        }
    }
}
