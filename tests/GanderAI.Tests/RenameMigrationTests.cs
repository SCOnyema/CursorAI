using GanderAI.App.Configuration;

namespace GanderAI.Tests;

public class EnvironmentVariableFallbackTests
{
    [Fact]
    public void TheNewName_IsReadFirst()
    {
        Dictionary<string, string> set = new() { ["GANDER_X1"] = "new", ["CURSORAI_X1"] = "old" };

        Assert.Equal("new", EnvironmentVariables.Read("GANDER_X1", n => set.GetValueOrDefault(n)));
    }

    [Fact]
    public void TheOldName_IsStillRead_WhenOnlyItIsSet()
    {
        Dictionary<string, string> set = new() { ["CURSORAI_X2"] = "old" };

        Assert.Equal("old", EnvironmentVariables.Read("GANDER_X2", n => set.GetValueOrDefault(n)));
    }

    [Fact]
    public void NeitherSet_IsNull_AndOtherVariablesHaveNoFallback()
    {
        Assert.Null(EnvironmentVariables.Read("GANDER_X3", _ => null));
        Assert.Null(EnvironmentVariables.Read("ANTHROPIC_API_KEY", n => n == "CURSORAI_ANTHROPIC_API_KEY" ? "x" : null));
    }

    [Fact]
    public void LegacyNames_SwapOnlyThePrefix()
    {
        Assert.Equal("CURSORAI_HOTKEY_STOP", EnvironmentVariables.LegacyName("GANDER_HOTKEY_STOP"));
        Assert.Equal("GEMINI_API_KEY", EnvironmentVariables.LegacyName("GEMINI_API_KEY"));
    }
}

public sealed class AppDataMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gander-migration-" + Guid.NewGuid().ToString("N"));

    private string Legacy => Path.Combine(_root, "CursorAI");

    private string Current => Path.Combine(_root, "GanderAI");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void NoOldFolder_DoesNothing()
    {
        Assert.Empty(AppDataFolder.MigrateFromLegacy(Legacy, Current));
        Assert.False(Directory.Exists(Current));
    }

    [Fact]
    public void TheOldFolder_IsMovedWhole_WhenTheNewOneDoesNotExist()
    {
        Write(Path.Combine(Legacy, "settings.json"), "{}");
        Write(Path.Combine(Legacy, "models", "ggml-small.en.bin"), "model");

        AppDataFolder.MigrateFromLegacy(Legacy, Current);

        Assert.False(Directory.Exists(Legacy));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(Current, "settings.json")));
        Assert.Equal("model", File.ReadAllText(Path.Combine(Current, "models", "ggml-small.en.bin")));
    }

    [Fact]
    public void WhenBothExist_MissingItemsMove_AndNewerOnesAreKept()
    {
        Write(Path.Combine(Legacy, "settings.json"), "old");
        Write(Path.Combine(Legacy, "models", "ggml-small.en.bin"), "model");
        Write(Path.Combine(Legacy, "logs", "cursorai-20261201.log"), "log");
        Write(Path.Combine(Current, "settings.json"), "new");
        Write(Path.Combine(Current, "logs", "ganderai-20261211.log"), "log");

        IReadOnlyList<string> messages = AppDataFolder.MigrateFromLegacy(Legacy, Current);

        Assert.Equal("new", File.ReadAllText(Path.Combine(Current, "settings.json")));
        Assert.True(File.Exists(Path.Combine(Current, "models", "ggml-small.en.bin")));
        Assert.True(File.Exists(Path.Combine(Current, "logs", "cursorai-20261201.log")));
        Assert.True(File.Exists(Path.Combine(Current, "logs", "ganderai-20261211.log")));

        // The conflicting old copy is left where it was, not deleted.
        Assert.Equal("old", File.ReadAllText(Path.Combine(Legacy, "settings.json")));
        Assert.Contains(messages, m => m.Contains("settings.json", StringComparison.Ordinal));
    }

    [Fact]
    public void AFileHeldOpen_IsLeftForNextTime_AndTheRestMoves()
    {
        Write(Path.Combine(Legacy, "settings.json"), "{}");
        Write(Path.Combine(Legacy, "logs", "cursorai-20261210.log"), "log");
        Directory.CreateDirectory(Current);

        using (new FileStream(Path.Combine(Legacy, "logs", "cursorai-20261210.log"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            IReadOnlyList<string> messages = AppDataFolder.MigrateFromLegacy(Legacy, Current);
            Assert.Contains(messages, m => m.Contains("retry", StringComparison.Ordinal));
        }

        Assert.True(File.Exists(Path.Combine(Current, "settings.json")));
        Assert.True(File.Exists(Path.Combine(Legacy, "logs", "cursorai-20261210.log")));

        // Next start picks up what was left.
        AppDataFolder.MigrateFromLegacy(Legacy, Current);
        Assert.True(File.Exists(Path.Combine(Current, "logs", "cursorai-20261210.log")));
        Assert.False(Directory.Exists(Legacy));
    }
}
