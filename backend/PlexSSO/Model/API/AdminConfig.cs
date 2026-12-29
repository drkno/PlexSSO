using System.Collections.Generic;
using PlexSSO.Model.Internal;

namespace PlexSSO.Model.API
{
    /// <summary>The runtime-editable part of config.json, as shown in the admin panel.</summary>
    public class AdminConfig
    {
        public string ServerIdentifier { get; set; }
        public string PlexPreferencesFile { get; set; }
        public string CookieDomain { get; set; }
        public string DefaultAccessDeniedMessage { get; set; }
        public Dictionary<string, PlexSsoConfig.AccessControl[]> AccessControls { get; set; } = new();
        public string[] DisabledPlugins { get; set; } = [];
        public bool RequireTwoFactorAuthentication { get; set; }
        public string[] TwoFactorExempt { get; set; } = [];
        public string TwoFactorRequiredMessage { get; set; }

        /// <summary>Settings given on the command line; they win on every start, so the panel shows them read-only.</summary>
        public string[] SetOnCommandLine { get; set; } = [];

        /// <summary>Settings the panel shows but that can only be changed in config.json.</summary>
        public string[] EditableOnlyInConfigFile { get; set; } = [];

        /// <summary>Where config.json is saved; plugin config files sit beside it.</summary>
        public string ConfigFile { get; set; }
    }

    public class AdminSaveResponse : BasicResponse
    {
        /// <summary>Settings that were saved but only take effect after PlexSSO restarts.</summary>
        public string[] RestartRequiredFor { get; }

        public string Error { get; }

        public AdminSaveResponse(bool success, string[] restartRequiredFor = null, string error = null) : base(success)
        {
            RestartRequiredFor = restartRequiredFor ?? [];
            Error = error;
        }
    }

    public class UserResponse
    {
        public bool LoggedIn { get; init; }

        /// <summary>The permanent ID of the Plex account, for ownerIdentifier and "uuid:" exemptions.</summary>
        public string UserIdentifier { get; init; }
        public string Username { get; init; }
        public string DisplayName { get; init; }
        public string Email { get; init; }
        public string Thumbnail { get; init; }
        public Types.AccessTier Tier { get; init; }
        public bool IsOwner { get; init; }

        /// <summary>Whether the admin panel is turned on in config.json.</summary>
        public bool AdminPanelEnabled { get; init; }
    }
}
