namespace GanderAI.App.Configuration;

/// <summary>
/// Settings a user can change without a rebuild or a terminal.
/// </summary>
/// <param name="GeminiApiKey">Gemini credential, or null when not configured.</param>
/// <param name="OpenAiApiKey">OpenAI credential, used only when that provider is selected.</param>
/// <param name="Provider">"gemini", "openai" or "claude"; null means the built-in default.</param>
/// <param name="GeminiModel">Gemini model override, or null for the built-in default.</param>
/// <param name="ConsentVersion">Privacy disclosure version the user agreed to, or null.</param>
/// <param name="OpenAiModel">OpenAI model override, or null for the built-in default.</param>
/// <param name="AnthropicApiKey">Anthropic credential, used only when Claude is selected.</param>
/// <param name="ClaudeModel">Claude model override, or null for the built-in default.</param>
/// <param name="FallbackProviders">
/// Comma-separated backup providers tried in order when the chosen one is temporarily
/// unavailable, or null for none.
/// </param>
public sealed record UserSettings(
    string? GeminiApiKey = null,
    string? OpenAiApiKey = null,
    string? Provider = null,
    string? GeminiModel = null,
    int? ConsentVersion = null,
    string? OpenAiModel = null,
    string? AnthropicApiKey = null,
    string? ClaudeModel = null,
    string? FallbackProviders = null)
{
    public static UserSettings Empty { get; } = new();

    public bool HasAnyCredential =>
        !string.IsNullOrWhiteSpace(GeminiApiKey)
        || !string.IsNullOrWhiteSpace(OpenAiApiKey)
        || !string.IsNullOrWhiteSpace(AnthropicApiKey);
}
