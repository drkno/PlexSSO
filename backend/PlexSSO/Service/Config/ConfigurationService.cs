using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using PlexSSO.Extensions;
using PlexSSO.Model;
using PlexSSO.Model.Internal;

namespace PlexSSO.Service.Config;

public class ConfigurationService : IConfigurationService
{
    private static readonly JsonSerializerOptions SerializerConfig = new JsonSerializerOptions
    {
        AllowTrailingCommas = true,
        Converters =
        {
            new JsonStringEnumConverter()
        },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };
    
    // The same on Linux and macOS
    private const int UnixErrorBusy = 16;
    private const int UnixErrorReadOnlyFileSystem = 30;

    private readonly IConfiguration _configuration;
    private readonly string _configDirectory;
    private readonly Dictionary<string, object> _pluginConfigs;
    private readonly object _saveLock = new();

    public ConfigurationService(IConfiguration configuration)
    {
        _configuration = configuration;
        _configDirectory = configuration[Constants.ConfigurationDirectoryKey] ?? Environment.CurrentDirectory;
        var configFile = Path.Join(_configDirectory, Constants.ConfigurationFileName);
        Config = LoadConfig<PlexSsoConfig>(configFile, configuration);
        _pluginConfigs = new Dictionary<string, object>();
        if (string.IsNullOrWhiteSpace(Config.PlexClientIdentifier))
        {
            Config.PlexClientIdentifier = "PlexSSO-" + Guid.NewGuid().ToString("N");
            SaveConfig(configFile, Config);
        }
    }

    public PlexSsoConfig Config { get; }

    public string GetConfigurationDirectory()
    {
        return _configDirectory;
    }

    public T GetPluginConfig<T>(string key)
    {
        if (_pluginConfigs.TryGetValue(key, out var config))
        {
            return (T)config;
        }
        var configFile = Path.Join(_configDirectory, key + "." + Constants.ConfigurationFileName);
        var pluginConfig = LoadConfig<T>(configFile, _configuration);
        _pluginConfigs[key] = pluginConfig;
        return pluginConfig;
    }

    public void SavePluginConfig<T>(string key, T value)
    {
        lock (_saveLock)
        {
            _pluginConfigs[key] = value;
            SaveConfig(GetPluginConfigFile(key), value);
        }
    }

    public void SaveConfig()
    {
        lock (_saveLock)
        {
            SaveConfig(Path.Join(_configDirectory, Constants.ConfigurationFileName), Config);
        }
    }

    public bool IsSetOnCommandLine(string propertyName)
    {
        return typeof(PlexSsoConfig).GetAnnotatedCliArgumentsAsEnumerable()
            .Any(pair => pair.Item1.Name == propertyName && _configuration[pair.Item2.Identifier] != null);
    }

    public JsonObject GetPluginConfigJson(string key)
    {
        lock (_saveLock)
        {
            if (_pluginConfigs.TryGetValue(key, out var cached))
            {
                return JsonSerializer.SerializeToNode(cached, cached.GetType(), SerializerConfig) as JsonObject;
            }
            var configFile = GetPluginConfigFile(key);
            return File.Exists(configFile)
                ? JsonNode.Parse(File.ReadAllText(configFile), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject
                : null;
        }
    }

    public void ReplacePluginConfigJson(string key, JsonObject value)
    {
        lock (_saveLock)
        {
            if (_pluginConfigs.TryGetValue(key, out var cached))
            {
                var type = cached.GetType();
                var updated = value.Deserialize(type, SerializerConfig)
                              ?? throw new JsonException("Config cannot be null");
                foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                             .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                                         && p.GetCustomAttribute<PlexSSO.Plugin.ManagedAttribute>() == null))
                {
                    var newValue = property.GetValue(updated);
                    // Preserve internal [Secret] string properties (e.g. OIDC signingKey / sessionIdKey)
                    // when omitted from a plugin config update payload.
                    if (property.PropertyType == typeof(string)
                        && property.GetCustomAttribute<PlexSSO.Plugin.SecretAttribute>() != null
                        // Ignoring case, as reading the config does: a key that was sent empty is meant to be cleared
                        && !value.Any(sent => sent.Key.Equals(property.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }
                    property.SetValue(cached, newValue);
                }
                SaveConfig(GetPluginConfigFile(key), cached);
            }
            else
            {
                SaveConfig(GetPluginConfigFile(key), value);
            }
        }
    }

    public Type GetPluginConfigType(string key)
    {
        lock (_saveLock)
        {
            return _pluginConfigs.TryGetValue(key, out var cached) ? cached?.GetType() : null;
        }
    }

    private string GetPluginConfigFile(string key)
    {
        return Path.Join(_configDirectory, key + "." + Constants.ConfigurationFileName);
    }

    private static T LoadConfig<T>(string configFile, IConfiguration configuration)
    {
        var config = File.Exists(configFile)
            ? JsonSerializer.Deserialize<T>(File.ReadAllText(configFile), SerializerConfig)
            : Activator.CreateInstance<T>();

        UpdateConfigWithCliOptions(ref config, configuration);
        SaveConfig(configFile, config);

        return config;
    }
    
    private static void SaveConfig<T>(string configFile, T config)
    {
        var json = JsonSerializer.Serialize(config, SerializerConfig);
        // Replace what a link points to, not the link itself
        if (new FileInfo(configFile).LinkTarget != null)
        {
            configFile = File.ResolveLinkTarget(configFile, returnFinalTarget: true)?.FullName ?? configFile;
        }
        var dir = Path.GetDirectoryName(Path.GetFullPath(configFile)) ?? Environment.CurrentDirectory;
        var tmpFile = Path.Join(dir, $".{Path.GetFileName(configFile)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            FileStream stream;
            try
            {
                stream = new FileStream(tmpFile, options);
            }
            catch (Exception e) when (IsNotPermitted(e))
            {
                // The file may be writable even though its directory isn't
                OverwriteConfig(configFile, json);
                return;
            }
            // Anything else that goes wrong, such as a full disk, must leave the existing file alone
            using (stream)
            {
                stream.Write(Encoding.UTF8.GetBytes(json));
                stream.Flush(flushToDisk: true);
            }
            try
            {
                File.Move(tmpFile, configFile, overwrite: true);
            }
            catch (Exception e) when (IsNotPermitted(e) || IsUnixError(e, UnixErrorBusy))
            {
                // A file that is itself a mount point, such as a single file mounted into a container, can't be replaced
                OverwriteConfig(configFile, json);
                return;
            }
            RestrictPermissions(configFile);
        }
        finally
        {
            if (File.Exists(tmpFile))
            {
                try { File.Delete(tmpFile); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private static void OverwriteConfig(string configFile, string json)
    {
        if (File.Exists(configFile))
        {
            RestrictPermissions(configFile);
        }
        // Not FileMode.Create, which would empty the file before there is anything to put in it
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using var stream = new FileStream(configFile, options);
        var content = Encoding.UTF8.GetBytes(json);
        stream.Write(content);
        stream.SetLength(content.Length);
        stream.Flush(flushToDisk: true);
    }

    private static bool IsNotPermitted(Exception e)
    {
        return e is UnauthorizedAccessException || IsUnixError(e, UnixErrorReadOnlyFileSystem);
    }

    // .NET has no exceptions of their own for these, but keeps the error number
    private static bool IsUnixError(Exception e, int error)
    {
        return !OperatingSystem.IsWindows() && e is IOException && e.HResult == error;
    }

    // Config files can hold secrets (OIDC signing key, service API keys), so keep them owner-only
    private static void RestrictPermissions(string configFile)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            File.SetUnixFileMode(configFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Console.WriteLine($"WARNING: could not restrict permissions on {configFile}: {e.Message}");
        }
    }

    private static void UpdateConfigWithCliOptions<T>(ref T config, IConfiguration configuration)
    {
        foreach (var (property, cliArgument) in typeof(T).GetAnnotatedCliArgumentsAsEnumerable())
        {
            object configVal = configuration[cliArgument.Identifier];
            if (configVal != null)
            {
                if (property.PropertyType != configVal.GetType())
                {
                    configVal = Activator.CreateInstance(property.PropertyType, configVal);
                }
                property.SetValue(config, configVal);
            }
        }
    }
}