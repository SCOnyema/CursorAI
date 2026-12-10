using System.Collections.Concurrent;

namespace GanderAI.App.Configuration;

/// <summary>
/// Reads Gander AI's environment variables, accepting the pre-rename CURSORAI_* names for a
/// transition period.
/// </summary>
/// <remarks>
/// Every GANDER_* variable was called CURSORAI_* until 2026-12. A setup that still uses the
/// old name keeps working, and the log says once per variable which name to change it to.
/// Only names are logged, never values: some of these hold API keys.
/// </remarks>
internal static class EnvironmentVariables
{
    internal const string Prefix = "GANDER_";

    internal const string LegacyPrefix = "CURSORAI_";

    private static readonly ConcurrentDictionary<string, bool> Warned = new(StringComparer.Ordinal);

    internal static string? Read(string name) => Read(name, Environment.GetEnvironmentVariable);

    /// <summary>The variable, or its CURSORAI_* predecessor when only that is set.</summary>
    internal static string? Read(string name, Func<string, string?> source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(source);

        string? value = source(name);
        if (!string.IsNullOrWhiteSpace(value) || !name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return value;
        }

        string legacy = LegacyName(name);
        string? legacyValue = source(legacy);
        if (!string.IsNullOrWhiteSpace(legacyValue) && Warned.TryAdd(legacy, true))
        {
            Console.WriteLine(
                $"Deprecated: {legacy} is set. Rename it to {name}; the old name will stop working in a later version.");
        }

        return legacyValue;
    }

    /// <summary>GANDER_X to CURSORAI_X.</summary>
    internal static string LegacyName(string name) =>
        name.StartsWith(Prefix, StringComparison.Ordinal) ? LegacyPrefix + name[Prefix.Length..] : name;
}
