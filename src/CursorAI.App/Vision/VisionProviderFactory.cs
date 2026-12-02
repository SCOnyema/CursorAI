using CursorAI.App.Configuration;

namespace CursorAI.App.Vision;

/// <summary>
/// Chooses the vision provider at startup from the process environment, so switching is a
/// configuration change rather than a rebuild. This is explicit selection, never fallback:
/// exactly one provider is constructed, an unrecognised name is an error rather than a
/// silent default, and no provider is ever substituted for another at runtime.
/// </summary>
internal static class VisionProviderFactory
{
    internal const string ProviderEnvironmentVariable = "CURSORAI_VISION_PROVIDER";
    internal const string DefaultProviderName = "gemini";
    internal const string FallbackEnvironmentVariable = "CURSORAI_FALLBACK_PROVIDERS";

    internal static IVisionProvider Create()
    {
        return Create(ResolveConfiguredName());
    }

    /// <summary>
    /// The provider that follows configuration: changing the provider in settings applies to
    /// the next request without a restart.
    /// </summary>
    internal static SwitchingVisionProvider CreateSwitching()
    {
        return new SwitchingVisionProvider(ResolveSelection, CreateFromSelection);
    }

    /// <summary>
    /// The chosen provider and its backups as one value, "primary|backup1,backup2", so a change
    /// to either rebuilds the chain.
    /// </summary>
    internal static string ResolveSelection()
    {
        string? fallbacks = AppConfiguration.Resolve(
            FallbackEnvironmentVariable,
            static settings => settings.FallbackProviders);
        return FormatSelection(ResolveConfiguredName(), fallbacks);
    }

    internal static string FormatSelection(string? primary, string? fallbacks)
    {
        string first = Normalize(primary);
        IEnumerable<string> backups = (fallbacks ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize)
            .Where(name => name != first)
            .Distinct();
        return $"{first}|{string.Join(",", backups)}";
    }

    /// <summary>
    /// Builds the provider for a selection. With no backups this is exactly the chosen
    /// provider; with backups it is a chain that moves on only when one is unavailable.
    /// </summary>
    internal static IVisionProvider CreateFromSelection(string? selection)
    {
        string[] halves = (selection ?? string.Empty).Split('|');
        string primary = Normalize(halves[0]);
        string[] backups = halves.Length > 1
            ? halves[1].Split(',', StringSplitOptions.RemoveEmptyEntries)
            : [];

        if (backups.Length == 0)
        {
            return Create(primary);
        }

        List<(string Name, IVisionProvider Provider)> chain = [];
        try
        {
            foreach (string name in backups.Prepend(primary))
            {
                chain.Add((name, Create(name)));
            }
        }
        catch
        {
            foreach ((_, IVisionProvider built) in chain)
            {
                built.Dispose();
            }

            throw;
        }

        return new FallbackVisionProvider(chain);
    }

    internal static string? ResolveConfiguredName()
    {
        return AppConfiguration.Resolve(
            ProviderEnvironmentVariable,
            static settings => settings.Provider);
    }

    /// <summary>Blank means the default; otherwise trimmed and lower-cased.</summary>
    internal static string Normalize(string? providerName)
    {
        return string.IsNullOrWhiteSpace(providerName)
            ? DefaultProviderName
            : providerName.Trim().ToLowerInvariant();
    }

    internal static IVisionProvider Create(string? providerName)
    {
        string selected = Normalize(providerName);

        return selected switch
        {
            "gemini" => new GeminiVisionProvider(),
            "openai" => new OpenAIVisionProvider(),
            "claude" => new ClaudeVisionProvider(),
            // One name for every endpoint that speaks the OpenAI chat-completions API:
            // OpenRouter, Groq, Together, Azure OpenAI, and local servers such as Ollama or
            // LM Studio. Which one is reached is a matter of configuration, not of code.
            "compatible" => new OpenAICompatibleVisionProvider(),
            _ => throw new InvalidOperationException(
                $"{ProviderEnvironmentVariable} is set to '{providerName}', which is not a known "
                + "vision provider. Valid values are 'gemini', 'openai', 'claude' and 'compatible'. Leave "
                + $"it unset to use '{DefaultProviderName}'.")
        };
    }
}
