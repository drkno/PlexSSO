using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Service.Config;

namespace PlexSSO.Service.Auth;

/// <summary>
/// Gives each sign-in an ID and an end date, so that signing out also invalidates copies of the cookie. Only the IDs of
/// signed-out sessions are stored, until they would have ended anyway.
///
/// The sign-in cookie is sent to every service on the cookie domain, so a second cookie that only this host receives
/// shows that a request comes from the browser that signed in, rather than from a service that kept the first cookie.
/// </summary>
public class SessionService
{
    public const string FileName = "revoked.sessions";

    private readonly string _file;
    private readonly IDataProtector _protector;
    private readonly ILogger<SessionService> _logger;
    private readonly object _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _revoked;

    public SessionService(IConfigurationService configurationService, IDataProtectionProvider dataProtection,
        ILogger<SessionService> logger)
    {
        _file = Path.Join(configurationService.GetConfigurationDirectory(), FileName);
        _protector = dataProtection.CreateProtector("PlexSSO.HostSession");
        _logger = logger;
        _revoked = Load();
    }

    public void Start(HttpContext context, Identity identity, bool remember)
    {
        // Signing in again replaces this browser's previous session
        Revoke(identity);
        identity.SessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        identity.SessionExpiresAt = DateTimeOffset.UtcNow.AddDays(
            remember ? Constants.RememberedSessionMaxDays : Constants.SessionMaxDays);
        context.Response.Cookies.Append(Constants.HostCookieName, _protector.Protect(identity.SessionId),
            GetHostCookieOptions(context, identity.SessionExpiresAt));
    }

    public void End(HttpContext context, Identity identity)
    {
        Revoke(identity);
        context.Response.Cookies.Delete(Constants.HostCookieName, GetHostCookieOptions(context, null));
    }

    /// <summary>False if signed out or too old, or from before sessions had IDs and so impossible to sign out.</summary>
    public bool IsValid(Identity identity)
    {
        if (string.IsNullOrEmpty(identity.SessionId) || !(identity.SessionExpiresAt > DateTimeOffset.UtcNow))
        {
            return false;
        }
        lock (_lock)
        {
            return !_revoked.ContainsKey(identity.SessionId);
        }
    }

    /// <summary>Whether this request comes from the browser that signed in, and not just someone with its cookie.</summary>
    public bool IsFromSignedInBrowser(HttpContext context, Identity identity)
    {
        if (string.IsNullOrEmpty(identity.SessionId)
            || !context.Request.Cookies.TryGetValue(Constants.HostCookieName, out var cookie))
        {
            return false;
        }
        try
        {
            return _protector.Unprotect(cookie) == identity.SessionId;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static CookieOptions GetHostCookieOptions(HttpContext context, DateTimeOffset? expires) => new()
    {
        // No domain: that is what keeps it from the other services
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = context.Request.IsHttps,
        Path = "/",
        Expires = expires
    };

    private void Revoke(Identity identity)
    {
        if (string.IsNullOrEmpty(identity.SessionId) || identity.SessionExpiresAt == null)
        {
            return;
        }
        lock (_lock)
        {
            foreach (var expired in _revoked.Where(s => s.Value < DateTimeOffset.UtcNow).Select(s => s.Key).ToList())
            {
                _revoked.Remove(expired);
            }
            _revoked[identity.SessionId] = identity.SessionExpiresAt.Value;
            Save();
        }
    }

    private Dictionary<string, DateTimeOffset> Load()
    {
        try
        {
            return File.Exists(_file)
                ? JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(_file)) ?? []
                : [];
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not read {file}. Copies of cookies from sessions that were signed out before now " +
                                "may work again until they expire", _file);
            return [];
        }
    }

    private void Save()
    {
        try
        {
            var temporary = _file + ".tmp";
            File.Delete(temporary);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var writer = new StreamWriter(temporary, options))
            {
                writer.Write(JsonSerializer.Serialize(_revoked));
            }
            File.Move(temporary, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(e, "Could not save {file}: signed-out sessions stay signed out only until PlexSSO restarts", _file);
        }
    }
}
