using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using PlexSSO.Model.Types;

namespace PlexSSO.Model.Internal
{
    public class PlexSsoConfig
    {
        [CliArgument("config")]
        public string ConfigFile { get; set; } = "config.json";

        [CliArgument("plugin_path")]
        public string PluginDirectory { get; set; } =
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

        [CliArgument("server", "s")]
        public ServerIdentifier ServerIdentifier { get; set; } = null;

        [CliArgument("preferences", "p")]
        public string PlexPreferencesFile { get; set; } = null;

        [CliArgument("cookie_domain", "c")]
        public string CookieDomain { get; set; } = ".example.com";
        public string DefaultAccessDeniedMessage { get; set; } = "Access Denied";
        public IDictionary<string, AccessControl[]> AccessControls { get; set; } = new Dictionary<string, AccessControl[]>()
        {
            { "example-service", new[] { new AccessControl { Exempt = new[] { new Username("some-exempt-user")  } } } }
        };

        /// <summary>
        /// Names (IPlugin.Name, e.g. "oidc") of plugins that should not be loaded, even though their
        /// *.Plugin.dll was discovered in pluginDirectory. A disabled plugin's services, endpoints and
        /// routes are never registered - this is stronger than a plugin-specific "enabled" config flag,
        /// since the plugin's controllers are not wired into routing at all. Matching is case-insensitive.
        /// </summary>
        public string[] DisabledPlugins { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Opt-in: when true, users must have two-factor authentication enabled on their Plex account to log in.
        /// Re-checked alongside the access tier, so turning 2FA off later also removes access.
        /// </summary>
        public bool RequireTwoFactorAuthentication { get; set; } = false;

        /// <summary>
        /// Usernames that are allowed to log in without two-factor authentication when it is required.
        /// </summary>
        public Username[] TwoFactorExempt { get; set; } = Array.Empty<Username>();

        /// <summary>
        /// Opt-in: enables the admin panel (/sso/admin) and its API for the Plex server owner. Off by default, since it
        /// lets whoever holds the owner's Plex account change PlexSSO's configuration. Only settable in config.json.
        /// </summary>
        public bool AdminPanelEnabled { get; set; } = false;

        /// <summary>
        /// When the admin panel is enabled, require the owner to have two-factor authentication on their Plex account
        /// to use it. Only settable in config.json.
        /// </summary>
        public bool AdminPanelRequireTwoFactor { get; set; } = true;

        public string TwoFactorRequiredMessage { get; set; } =
            "Two-factor authentication must be enabled on your Plex account to use this service.";

        [Obsolete]
        public IDictionary<string, IDictionary<string, string>> Plugins { get; set; } = new Dictionary<string, IDictionary<string, string>>();

        [Obsolete]
        public string TryGetPluginConfigValue(string pluginName, string key)
        {
            if (!(Plugins?.TryGetValue(pluginName, out var pluginConfig) ?? false))
            {
                return null;
            }
            if (!(pluginConfig?.TryGetValue(key, out var value) ?? false))
            {
                return null;
            }
            return value;
        }

        public override string ToString()
        {
            var accessControls = string.Join('\n', AccessControls.Select(control => $"{control.Key}: [\n"
                + string.Join("\n\t", control.Value.Select(ctrl => ctrl.ToString())) + "\n]"));
            return $"ServerIdentifier = {ServerIdentifier}\n" +
                   $"PlexPreferencesFile = {PlexPreferencesFile}\n" +
                   $"CookieDomain = {CookieDomain}\n" +
                   $"DisabledPlugins = [{string.Join(',', DisabledPlugins)}]\n" +
                   $"RequireTwoFactorAuthentication = {RequireTwoFactorAuthentication}\n" +
                   $"AdminPanelEnabled = {AdminPanelEnabled}\n" +
                   $"AdminPanelRequireTwoFactor = {AdminPanelRequireTwoFactor}\n" +
                   $"TwoFactorExempt = [{string.Join(',', (IEnumerable<Username>) TwoFactorExempt ?? [])}]\n" +
                   $"AccessControls = {{\n{accessControls}\n}}\n" +
                   $"DefaultAccessDeniedMessage = {DefaultAccessDeniedMessage}";
        }

        public class AccessControl
        {
            public string Path { get; set; } = "/";
            public AccessTier? MinimumAccessTier { get; set; } = AccessTier.NormalUser;
            public ControlType ControlType { get; set; } = ControlType.Block;
            public Username[] Exempt { get; set; } = new Username[0];
            public string BlockMessage { get; set; }

            public override string ToString()
            {
                return $"Path = {Path}\n" +
                    $"MinimumAccessTier = {MinimumAccessTier}\n" +
                    $"ControlType = {ControlType}\n" +
                    $"Exempt = [{string.Join(',', (IEnumerable<Username>) Exempt)}]\n" +
                    $"BlockMessage = {BlockMessage}";
            }
        }

        public enum ControlType
        {
            Block,
            Allow
        }
    }
}
