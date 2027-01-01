using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Plugin;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;
using PlexSSO.Service.PlexClient;
using PlexSSO.Service.Plugin;

namespace PlexSSO.Controllers
{
    /// <summary>
    /// Runtime configuration for the server owner. The panel is off unless adminPanelEnabled is set in config.json, and
    /// every action requires a signed-in user whose access tier is Owner and (by default) who has Plex 2FA enabled.
    /// </summary>
    [ApiController]
    [Route(Constants.ControllerPath)]
    public class AdminController : CommonAuthController
    {
        /// <summary>Sent in place of a stored secret; sending it back keeps the stored value.</summary>
        public const string SecretPlaceholder = "********";

        public const string TwoFactorRequiredError = "twoFactorRequired";
        public const string TwoFactorUnavailableError = "twoFactorUnavailable";
        public const string SignInAgainError = "signInAgain";

        private static readonly string[] SecretNameParts = ["secret", "key", "password", "token"];
        private static readonly TimeSpan TwoFactorCacheDuration = TimeSpan.FromMinutes(5);

        /// <summary>Settings shown in the panel but only changeable in config.json (they name paths on the host).</summary>
        private static readonly string[] EditableOnlyInConfigFile = ["plexPreferencesFile"];

        private readonly IConfigurationService _configurationService;
        private readonly PluginInventory _pluginInventory;
        private readonly IPlexClient _plexClient;
        private readonly SessionService _sessions;
        private readonly IMemoryCache _cache;
        private readonly ILogger<AdminController> _logger;

        public AdminController(IConfigurationService configurationService,
                               PluginInventory pluginInventory,
                               IPlexClient plexClient,
                               SessionService sessions,
                               IMemoryCache cache,
                               ILogger<AdminController> logger)
        {
            _configurationService = configurationService;
            _pluginInventory = pluginInventory;
            _plexClient = plexClient;
            _sessions = sessions;
            _cache = cache;
            _logger = logger;
        }

        [HttpGet("config")]
        public async Task<ActionResult<AdminConfig>> GetConfig()
        {
            if (await RejectNonAdmin() is { } rejection) return rejection;

            var config = _configurationService.Config;
            return new AdminConfig
            {
                ServerIdentifier = config.ServerIdentifier?.Value,
                PlexPreferencesFile = config.PlexPreferencesFile,
                CookieDomain = config.CookieDomain,
                DefaultAccessDeniedMessage = config.DefaultAccessDeniedMessage,
                AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>(config.AccessControls ?? new Dictionary<string, PlexSsoConfig.AccessControl[]>()),
                DisabledPlugins = config.DisabledPlugins ?? [],
                RequireTwoFactorAuthentication = config.RequireTwoFactorAuthentication,
                TwoFactorExempt = (config.TwoFactorExempt ?? []).Select(user => user.Value).ToArray(),
                TwoFactorRequiredMessage = config.TwoFactorRequiredMessage,
                SetOnCommandLine = new[] { nameof(PlexSsoConfig.ServerIdentifier), nameof(PlexSsoConfig.PlexPreferencesFile), nameof(PlexSsoConfig.CookieDomain) }
                    .Where(_configurationService.IsSetOnCommandLine)
                    .Select(name => JsonNamingPolicy.CamelCase.ConvertName(name))
                    .ToArray(),
                EditableOnlyInConfigFile = EditableOnlyInConfigFile,
                ConfigFile = System.IO.Path.Join(_configurationService.GetConfigurationDirectory(), Constants.ConfigurationFileName)
            };
        }

        [HttpPut("config")]
        [ValidateAntiForgeryToken]
        public async Task<ActionResult<AdminSaveResponse>> SaveConfig([FromBody] AdminConfig update)
        {
            if (await RejectNonAdmin() is { } rejection) return rejection;

            var error = Validate(update);
            if (error != null)
            {
                return BadRequest(new AdminSaveResponse(false, error: error));
            }

            var config = _configurationService.Config;
            var restartRequiredFor = new List<string>();

            if (!_configurationService.IsSetOnCommandLine(nameof(PlexSsoConfig.ServerIdentifier)))
            {
                config.ServerIdentifier = string.IsNullOrWhiteSpace(update.ServerIdentifier)
                    ? null
                    : new ServerIdentifier(update.ServerIdentifier.Trim());
            }
            // PlexPreferencesFile is deliberately not updated: it is a path on the host, so only config.json sets it
            if (!_configurationService.IsSetOnCommandLine(nameof(PlexSsoConfig.CookieDomain))
                && update.CookieDomain.Trim() != config.CookieDomain)
            {
                config.CookieDomain = update.CookieDomain.Trim();
                restartRequiredFor.Add("cookieDomain");
            }

            var disabledPlugins = update.DisabledPlugins
                .Select(name => name.Trim())
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (!disabledPlugins.ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(config.DisabledPlugins ?? []))
            {
                restartRequiredFor.Add("disabledPlugins");
            }
            config.DisabledPlugins = disabledPlugins;

            config.DefaultAccessDeniedMessage = update.DefaultAccessDeniedMessage;
            config.RequireTwoFactorAuthentication = update.RequireTwoFactorAuthentication;
            config.TwoFactorExempt = update.TwoFactorExempt
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => new Username(name.Trim()))
                .ToArray();
            if (!string.IsNullOrWhiteSpace(update.TwoFactorRequiredMessage))
            {
                config.TwoFactorRequiredMessage = update.TwoFactorRequiredMessage;
            }
            // Swap in a new dictionary rather than mutating, so in-flight requests see either the old or new rules
            config.AccessControls = update.AccessControls.ToDictionary(
                pair => pair.Key.Trim(),
                pair => pair.Value.Select(rule => new PlexSsoConfig.AccessControl
                {
                    Path = rule.Path.Trim(),
                    MinimumAccessTier = rule.MinimumAccessTier,
                    ControlType = rule.ControlType,
                    Exempt = (rule.Exempt ?? []).Where(user => user != null).ToArray(),
                    BlockMessage = string.IsNullOrWhiteSpace(rule.BlockMessage) ? null : rule.BlockMessage
                }).ToArray(),
                StringComparer.OrdinalIgnoreCase);

            _configurationService.SaveConfig();
            _logger.LogInformation("Configuration updated by {user} from the admin panel", Identity.Username);
            return new AdminSaveResponse(true, restartRequiredFor.ToArray());
        }

        [HttpGet("plugins")]
        public async Task<ActionResult<IEnumerable<object>>> GetPlugins()
        {
            if (await RejectNonAdmin() is { } rejection) return rejection;

            return _pluginInventory.Plugins
                .Select(plugin => new
                {
                    plugin.Name,
                    plugin.DisplayName,
                    plugin.Description,
                    plugin.Enabled,
                    HasConfig = plugin.Enabled && _configurationService.GetPluginConfigJson(plugin.Name) != null,
                    ConfigFields = plugin.Enabled ? plugin.ConfigFields : []
                })
                .ToList();
        }

        [HttpGet("plugins/{name}/config")]
        public async Task<ActionResult<JsonObject>> GetPluginConfig(string name)
        {
            if (await RejectNonAdmin() is { } rejection) return rejection;
            var plugin = _pluginInventory.FindLoaded(name);
            if (plugin == null) return NotFound();

            var config = _configurationService.GetPluginConfigJson(name);
            if (config == null) return NotFound();
            MaskSecrets(config, _configurationService.GetPluginConfigType(name), GetSecretFields(plugin));
            return config;
        }

        [HttpPut("plugins/{name}/config")]
        [ValidateAntiForgeryToken]
        public async Task<ActionResult<AdminSaveResponse>> SavePluginConfig(string name, [FromBody] JsonObject update)
        {
            if (await RejectNonAdmin() is { } rejection) return rejection;
            var plugin = _pluginInventory.FindLoaded(name);
            if (plugin == null || update == null) return NotFound();

            var existing = _configurationService.GetPluginConfigJson(name) ?? new JsonObject();
            var addressFields = plugin.ConfigFields
                .Where(field => string.Equals(field.Type, "url", StringComparison.OrdinalIgnoreCase))
                .Select(field => field.Name);
            var savedSecrets = existing.DeepClone().AsObject();
            MaskSecrets(savedSecrets, _configurationService.GetPluginConfigType(name), GetSecretFields(plugin));
            if (WouldSendSecretElsewhere(update, existing, savedSecrets, addressFields))
            {
                return BadRequest(new AdminSaveResponse(false, error:
                    "The address changed, so enter the API key again. This stops a saved key being sent to somewhere new."));
            }
            var unrestorable = RestoreSecrets(update, existing);
            if (unrestorable.Count > 0)
            {
                return BadRequest(new AdminSaveResponse(false, error:
                    $"There's no saved secret to keep for {string.Join(", ", unrestorable)}. " +
                    "This happens when a client ID is changed: enter or generate a new secret for it."));
            }
            try
            {
                _configurationService.ReplacePluginConfigJson(name, update);
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
            {
                return BadRequest(new AdminSaveResponse(false, error: "That configuration isn't valid for this plugin."));
            }
            _logger.LogInformation("Plugin {plugin} configuration updated by {user} from the admin panel", name, Identity.Username);
            return new AdminSaveResponse(true);
        }

        private async Task<ActionResult> RejectNonAdmin()
        {
            var config = _configurationService.Config;
            if (!config.AdminPanelEnabled)
            {
                return NotFound();
            }
            if (!Identity.IsAuthenticated)
            {
                return StatusCode(401);
            }
            if (Identity.AccessTier != AccessTier.Owner)
            {
                _logger.LogWarning("Blocked admin panel access for {user}: not the server owner", Identity.Username);
                return StatusCode(403);
            }
            if (!_sessions.IsFromSignedInBrowser(HttpContext, Identity))
            {
                // Every service receives the sign-in cookie, so on its own it isn't enough to change the configuration
                _logger.LogWarning("Blocked admin panel access for {user}: not from the browser that signed in", Identity.Username);
                return StatusCode(403, new AdminSaveResponse(false, error: SignInAgainError));
            }
            if (config.AdminPanelRequireTwoFactor)
            {
                var twoFactorEnabled = await IsTwoFactorEnabled(Identity.AccessToken);
                if (twoFactorEnabled != true)
                {
                    _logger.LogWarning("Blocked admin panel access for {user}: Plex two-factor authentication is {state}",
                        Identity.Username, twoFactorEnabled == null ? "unknown" : "disabled");
                    return StatusCode(403, new AdminSaveResponse(false,
                        error: twoFactorEnabled == null ? TwoFactorUnavailableError : TwoFactorRequiredError));
                }
            }
            return null;
        }

        private async Task<bool?> IsTwoFactorEnabled(AccessToken token)
        {
            var key = "admin-2fa:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.Value)));
            if (_cache.TryGetValue(key, out bool cached))
            {
                return cached;
            }
            var enabled = await _plexClient.IsTwoFactorEnabled(token);
            // Fail closed and don't cache when plex.tv can't say
            if (enabled != null)
            {
                _cache.Set(key, enabled.Value, TwoFactorCacheDuration);
            }
            return enabled;
        }

        private string Validate(AdminConfig update)
        {
            if (update == null)
            {
                return "No configuration was sent.";
            }
            if (string.IsNullOrWhiteSpace(update.CookieDomain)
                && !_configurationService.IsSetOnCommandLine(nameof(PlexSsoConfig.CookieDomain)))
            {
                return "Cookie domain is required.";
            }
            if (string.IsNullOrWhiteSpace(update.ServerIdentifier)
                && string.IsNullOrWhiteSpace(_configurationService.Config.PlexPreferencesFile)
                && !_configurationService.IsSetOnCommandLine(nameof(PlexSsoConfig.ServerIdentifier)))
            {
                return "Set the Plex server identifier (or the path to Preferences.xml in config.json).";
            }
            update.AccessControls ??= new Dictionary<string, PlexSsoConfig.AccessControl[]>();
            update.DisabledPlugins ??= [];
            update.TwoFactorExempt ??= [];
            var seenServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (service, rules) in update.AccessControls)
            {
                if (string.IsNullOrWhiteSpace(service))
                {
                    return "Every service needs a name.";
                }
                if (!seenServices.Add(service.Trim()))
                {
                    return $"Duplicate service name: {service.Trim()}.";
                }
                foreach (var rule in rules ?? [])
                {
                    if (rule == null || string.IsNullOrWhiteSpace(rule.Path) || !rule.Path.Trim().StartsWith('/'))
                    {
                        return $"Rules for {service} need a path starting with /.";
                    }
                    if (rule.MinimumAccessTier is null or AccessTier.Failure)
                    {
                        return $"A rule for {service} has an invalid access tier.";
                    }
                }
            }
            if (update.AccessControls.Values.Any(rules => rules == null))
            {
                update.AccessControls = update.AccessControls
                    .ToDictionary(pair => pair.Key, pair => pair.Value ?? []);
            }
            return null;
        }

        /// <summary>Whether a plugin that calls an address field with a secret would send a saved one to a new address.</summary>
        private static bool WouldSendSecretElsewhere(JsonObject update, JsonObject existing, JsonObject maskedExisting,
            IEnumerable<string> addressFields)
        {
            // Secrets that are left out are kept, just like those sent as the placeholder
            var keepsSecret = update.Any(property => IsPlaceholder(property.Value))
                              || maskedExisting.Any(saved => IsPlaceholder(saved.Value) && !update.Any(sent =>
                                  sent.Key.Equals(saved.Key, StringComparison.OrdinalIgnoreCase)));
            if (!keepsSecret)
            {
                return false;
            }
            var fields = new HashSet<string>(addressFields ?? [], StringComparer.OrdinalIgnoreCase) { "publicHostname" };
            return fields.Any(field =>
            {
                var current = GetFieldValues(existing, field).FirstOrDefault() ?? string.Empty;
                return GetFieldValues(update, field).Any(hostname => hostname.Length > 0 && hostname != current);
            });
        }

        private static bool IsPlaceholder(JsonNode node)
        {
            return node is JsonValue value && value.TryGetValue<string>(out var text) && text == SecretPlaceholder;
        }

        private static HashSet<string> GetSecretFields(DiscoveredPlugin plugin)
        {
            return plugin.ConfigFields
                .Where(field => field.Secret)
                .Select(field => field.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        // Any of them could be the one used: property names are matched ignoring case when the config is read
        private static IEnumerable<string> GetFieldValues(JsonObject config, string fieldName)
        {
            return config
                .Where(property => property.Key.Equals(fieldName, StringComparison.OrdinalIgnoreCase))
                .Select(property => property.Value?.ToString() ?? string.Empty);
        }

        private static bool IsSecretName(string name)
        {
            return SecretNameParts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Replaces secrets with <see cref="SecretPlaceholder"/>. A property is a secret if the plugin's config type
        /// marks it <see cref="SecretAttribute"/>, if its <see cref="PluginConfigField"/> marks <c>Secret = true</c>,
        /// or, as a fallback for configs without a known type, if it is a string whose name looks like a secret.
        /// </summary>
        public static void MaskSecrets(JsonNode node, Type type = null, ISet<string> secretFields = null)
        {
            switch (node)
            {
                case JsonObject obj:
                    var dictionaryValueType = GetDictionaryValueType(type);
                    foreach (var (key, value) in obj.ToList())
                    {
                        var property = dictionaryValueType == null ? FindProperty(type, key) : null;
                        var markedSecret = property?.GetCustomAttribute<SecretAttribute>() != null
                                           || secretFields?.Contains(key) == true;
                        var namedSecret = value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out _) && IsSecretName(key);
                        if ((markedSecret || namedSecret) && value != null && value.ToString().Length > 0)
                        {
                            obj[key] = SecretPlaceholder;
                        }
                        else
                        {
                            MaskSecrets(value, dictionaryValueType ?? property?.PropertyType);
                        }
                    }
                    break;
                case JsonArray array:
                    var elementType = GetElementType(type);
                    foreach (var item in array)
                    {
                        MaskSecrets(item, elementType);
                    }
                    break;
            }
        }

        private static PropertyInfo FindProperty(Type type, string jsonName)
        {
            return type?.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p => string.Equals(p.Name, jsonName, StringComparison.OrdinalIgnoreCase));
        }

        private static Type GetDictionaryValueType(Type type)
        {
            var dictionary = type == null ? null : FindGeneric(type, typeof(IDictionary<,>));
            return dictionary?.GetGenericArguments()[1];
        }

        private static Type GetElementType(Type type)
        {
            if (type == null || type == typeof(string))
            {
                return null;
            }
            return type.IsArray ? type.GetElementType() : FindGeneric(type, typeof(IEnumerable<>))?.GetGenericArguments()[0];
        }

        private static Type FindGeneric(Type type, Type definition)
        {
            return type.IsGenericType && type.GetGenericTypeDefinition() == definition
                ? type
                : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == definition);
        }

        /// <summary>
        /// Puts stored secrets back wherever the update still carries the placeholder. Returns the paths of any
        /// placeholders with no stored value to restore (e.g. an OIDC client whose clientId changed), which would
        /// otherwise silently clear that secret.
        /// </summary>
        internal static List<string> RestoreSecrets(JsonNode update, JsonNode existing)
        {
            var unrestorable = new List<string>();
            RestoreSecrets(update, existing, "", unrestorable);
            return unrestorable;
        }

        private static void RestoreSecrets(JsonNode update, JsonNode existing, string path, List<string> unrestorable)
        {
            switch (update)
            {
                case JsonObject obj:
                    var existingObj = existing as JsonObject;
                    foreach (var (key, value) in obj.ToList())
                    {
                        var existingValue = GetIgnoringCase(existingObj, key);
                        var childPath = path.Length == 0 ? key : $"{path}.{key}";
                        if (value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text)
                                                         && text == SecretPlaceholder)
                        {
                            if (existingValue == null)
                            {
                                unrestorable.Add(childPath);
                            }
                            obj[key] = existingValue?.DeepClone();
                        }
                        else
                        {
                            RestoreSecrets(value, existingValue, childPath, unrestorable);
                        }
                    }
                    break;
                case JsonArray array:
                    var existingArray = existing as JsonArray;
                    for (var i = 0; i < array.Count; i++)
                    {
                        RestoreSecrets(array[i], FindMatchingElement(array[i], existingArray, i), $"{path}[{i}]", unrestorable);
                    }
                    break;
            }
        }

        private static JsonNode GetIgnoringCase(JsonObject obj, string name)
        {
            return obj?.FirstOrDefault(property => property.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
        }

        // Array entries such as OIDC clients can be reordered or deleted, so match them by clientId before position
        private static JsonNode FindMatchingElement(JsonNode element, JsonArray existing, int index)
        {
            if (existing == null)
            {
                return null;
            }
            var id = GetIgnoringCase(element as JsonObject, "clientId")?.ToString();
            if (id != null)
            {
                return existing.FirstOrDefault(candidate => GetIgnoringCase(candidate as JsonObject, "clientId")?.ToString() == id);
            }
            return index < existing.Count ? existing[index] : null;
        }
    }
}
