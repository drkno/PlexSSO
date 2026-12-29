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

        /// <summary>
        /// Optional: the Plex account ID (UUID) of the server's owner. When set, nobody else is ever given Owner access,
        /// whatever plex.tv says about who owns the server. Only settable in config.json.
        /// </summary>
        public string OwnerIdentifier { get; set; } = null;

        /// <summary>
        /// The number plex.tv knows the <see cref="OwnerIdentifier"/> account by when it says who shared a server. Filled
        /// in when that account signs in. Must be removed if OwnerIdentifier is changed.
        /// </summary>
        public long? OwnerAccountId { get; set; } = null;

        /// <summary>
        /// How this installation identifies itself to plex.tv. Generated on first run, and unique so that sign-ins to
        /// other applications can't be used here.
        /// </summary>
        public string PlexClientIdentifier { get; set; } = null;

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
        /// Usernames (or account IDs, as "uuid:...") that are allowed to log in without two-factor authentication when it is required.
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

        // Printed at startup, and people share those logs: so not who the owner or anyone exempt is
        public override string ToString()
        {
            static string IsSet(string value) => string.IsNullOrWhiteSpace(value) ? "not set" : "set";
            var accessControls = string.Join('\n', (AccessControls ?? new Dictionary<string, AccessControl[]>()).Select(control => $"{control.Key}: [\n"
                + string.Join("\n\t", (control.Value ?? []).Select(ctrl => ctrl.ToString())) + "\n]"));
            return $"ServerIdentifier = {IsSet(ServerIdentifier?.Value)}\n" +
                   $"OwnerIdentifier = {IsSet(OwnerIdentifier)}\n" +
                   $"PlexPreferencesFile = {PlexPreferencesFile}\n" +
                   $"CookieDomain = {CookieDomain}\n" +
                   $"DisabledPlugins = [{string.Join(',', DisabledPlugins ?? [])}]\n" +
                   $"RequireTwoFactorAuthentication = {RequireTwoFactorAuthentication}\n" +
                   $"AdminPanelEnabled = {AdminPanelEnabled}\n" +
                   $"AdminPanelRequireTwoFactor = {AdminPanelRequireTwoFactor}\n" +
                   $"TwoFactorExempt = {TwoFactorExempt?.Length ?? 0} user(s)\n" +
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
                    $"Exempt = {Exempt?.Length ?? 0} user(s)\n" +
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
