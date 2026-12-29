using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Service.Config;

namespace PlexSSO.Oidc.Plugin.Service;

/// <summary>
/// Client sessions that may need ending later, kept across restarts. The file holds Plex tokens, so it is encrypted
/// with the same keys as the sign-in cookie and only readable by the user PlexSSO runs as.
/// </summary>
public class OidcSessionStore : IOidcSessionStore
{
    public const string FileName = "oidc.sessions";

    /// <summary>Per user and client, so repeatedly signing in can't grow the file without limit.</summary>
    public const int MaxSessionsPerUserAndClient = 20;

    /// <summary>Including ended sessions the client hasn't been told about yet, e.g. because it is down.</summary>
    public const int MaxRecordsPerUserAndClient = 100;

    private readonly string _file;
    private readonly IDataProtector _protector;
    private readonly ILogger<OidcSessionStore> _logger;
    private readonly object _lock = new();
    private List<OidcSession> _sessions;

    public OidcSessionStore(IConfigurationService configurationService, IDataProtectionProvider dataProtection,
        ILogger<OidcSessionStore> logger)
    {
        _file = Path.Join(configurationService.GetConfigurationDirectory(), FileName);
        _protector = dataProtection.CreateProtector("PlexSSO.Oidc.Sessions");
        _logger = logger;
        _sessions = Load();
    }

    public IReadOnlyList<OidcSession> GetAll()
    {
        lock (_lock)
        {
            return _sessions.ToArray();
        }
    }

    public event Action SurplusEnded;

    public void Add(OidcSession session)
    {
        HashSet<string> surplus;
        lock (_lock)
        {
            surplus = _sessions
                .Where(s => s.EndedAt == null && s.ClientId == session.ClientId && s.UserIdentifier == session.UserIdentifier)
                .OrderByDescending(s => s.CreatedAt)
                .Skip(MaxSessionsPerUserAndClient - 1)
                .Select(s => s.SessionId)
                .ToHashSet();
            var dropped = _sessions
                .Where(s => s.EndedAt != null && s.ClientId == session.ClientId && s.UserIdentifier == session.UserIdentifier)
                .OrderByDescending(s => s.EndedAt)
                .Skip(MaxRecordsPerUserAndClient - MaxSessionsPerUserAndClient)
                .Select(s => s.SessionId)
                .ToHashSet();
            if (dropped.Count > 0)
            {
                _logger.LogError("Too many sessions for {user} at OIDC client {client} are waiting to be ended: " +
                                 "giving up on the oldest, which may stay signed in", session.Username, session.ClientId);
            }
            Save(_sessions.Where(s => !dropped.Contains(s.SessionId))
                .Select(s => surplus.Contains(s.SessionId) ? AsEnded(s) : s)
                .Append(session)
                .ToList());
        }
        if (surplus.Count > 0)
        {
            SurplusEnded?.Invoke();
        }
    }

    public bool End(Func<OidcSession, bool> predicate)
    {
        lock (_lock)
        {
            if (!_sessions.Any(s => s.EndedAt == null && predicate(s)))
            {
                return false;
            }
            Save(_sessions.Select(s => s.EndedAt == null && predicate(s) ? AsEnded(s) : s)
                .ToList());
            return true;
        }
    }

    public void SetAccessTier(string sessionId, string accessTier)
    {
        lock (_lock)
        {
            Save(_sessions.Select(s => s.SessionId == sessionId ? s with { AccessTier = accessTier } : s).ToList());
        }
    }

    public void Remove(string sessionId)
    {
        lock (_lock)
        {
            Save(_sessions.Where(s => s.SessionId != sessionId).ToList());
        }
    }

    private static OidcSession AsEnded(OidcSession session) =>
        session with { EndedAt = DateTime.UtcNow, AccessToken = null };

    private List<OidcSession> Load()
    {
        try
        {
            return File.Exists(_file)
                ? JsonSerializer.Deserialize<List<OidcSession>>(_protector.Unprotect(File.ReadAllText(_file))) ?? []
                : [];
        }
        catch (Exception e)
        {
            // Keep it, so it isn't overwritten and can be put back once the cause (e.g. missing keys) is fixed
            var backup = $"{_file}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            _logger.LogError(e, "Could not read {file}, moving it to {backup}. Until it is restored, the sessions in it " +
                                "can't be ended from here", _file, backup);
            try
            {
                File.Move(_file, backup, overwrite: true);
            }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(moveError, "Could not move {file}", _file);
            }
            return [];
        }
    }

    private void Save(List<OidcSession> sessions)
    {
        // Memory first: if the disk write fails, sessions can still be ended until the next restart
        _sessions = sessions;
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
                writer.Write(_protector.Protect(JsonSerializer.Serialize(sessions)));
            }
            File.Move(temporary, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _logger.LogError(e, "Could not save {file}", _file);
        }
    }
}
