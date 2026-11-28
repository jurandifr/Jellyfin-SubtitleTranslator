using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SubtitleTranslator.Configuration;

/// <summary>
/// Settings for the subtitle translator.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the OpenAI-compatible base URL of the local model server.
    /// </summary>
    public string LmStudioBaseUrl { get; set; } = "http://localhost:1234/v1";

    /// <summary>
    /// Gets or sets the optional model identifier. If empty, the first loaded model is used.
    /// </summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the optional API key.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the default target language.
    /// </summary>
    public string DefaultTargetLanguage { get; set; } = "pt-BR";
}
