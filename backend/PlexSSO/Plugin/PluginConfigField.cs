namespace PlexSSO.Plugin
{
    /// <summary>
    /// Describes one editable setting in a plugin's config file so the admin panel can render a form for it
    /// without hardcoding plugin-specific UI.
    /// </summary>
    public record PluginConfigField(
        string Name,
        string Label,
        string Hint = null,
        string Placeholder = null,
        string Type = "text",
        bool Secret = false);
}
