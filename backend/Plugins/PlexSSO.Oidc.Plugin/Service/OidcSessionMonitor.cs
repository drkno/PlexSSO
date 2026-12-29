using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;

namespace PlexSSO.Oidc.Plugin.Service;

/// <summary>
/// Ends sessions at OIDC clients. Clients keep their own session after signing in and don't come back to PlexSSO, so
/// this re-checks each user's Plex access and access rules in the background, and tells the client (via back-channel
/// logout) when the user has lost access, signed out, or reached the maximum session lifetime.
/// </summary>
public class OidcSessionMonitor(
    IOidcSessionStore store,
    IOidcService oidcService,
    AccessTierRevalidator accessTierRevalidator,
    IAuthValidator authValidator,
    IConfigurationService configurationService,
    IHttpClientFactory httpClientFactory,
    ILogger<OidcSessionMonitor> logger)
    : BackgroundService, ISignOutHandler, IOidcSessionMonitor
{
    public const string HttpClientName = "oidc-backchannel-logout";

    // Plex access itself is cached for an hour (AccessTierRevalidator); this is how soon rule changes and retries happen
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AccessCheckTimeout = TimeSpan.FromSeconds(15);
    private const int MaxLifetimeDays = 3650;
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(7);

    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly HashSet<string> _failedSessions = [];

    public void OnSignedOut(Identity identity)
    {
        EndUser(identity.UserIdentifier?.Value);
    }

    public void EndSession(string sessionId)
    {
        // Needs no sign-in, so repeating it mustn't keep the monitor busy
        if (store.End(session => session.SessionId == sessionId))
        {
            Wake();
        }
    }

    private void EndUser(string userIdentifier)
    {
        if (string.IsNullOrEmpty(userIdentifier))
        {
            return;
        }
        // Codes first, so one can't become a new session after the existing ones were ended
        oidcService.RevokeAuthorizationCodes(userIdentifier);
        // Every device: PlexSSO's own cookie is short-lived, so it can't tell which client sessions this browser started
        if (store.End(session => session.UserIdentifier == userIdentifier))
        {
            Wake();
        }
    }

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // already due to run
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        store.SurplusEnded += Wake;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckSessions(stoppingToken);
                await _wake.WaitAsync(Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Checking OIDC client sessions failed");
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    public async Task CheckSessions(CancellationToken cancellationToken)
    {
        // Known logouts go first, so checking everyone's access (which can be slow) never holds them up
        await SendLogouts(cancellationToken);

        foreach (var session in store.GetAll().Where(session => session.EndedAt == null))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await ShouldEnd(session).WaitAsync(AccessCheckTimeout, cancellationToken))
                {
                    // Including one they could still start with a code from just before
                    oidcService.RevokeAuthorizationCodes(session.UserIdentifier, session.ClientId);
                    store.End(s => s.SessionId == session.SessionId);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // One session that can't be checked mustn't stop the others from being ended
                logger.LogError(e, "Could not check the access of {user} to OIDC client {client}",
                    session.Username, session.ClientId);
            }
            if (_wake.Wait(0, CancellationToken.None))
            {
                await SendLogouts(cancellationToken);
            }
        }

        await SendLogouts(cancellationToken);
    }

    private async Task SendLogouts(CancellationToken cancellationToken)
    {
        var unreachableClients = new HashSet<string>();
        foreach (var session in store.GetAll().Where(session => session.EndedAt != null))
        {
            var result = unreachableClients.Contains(session.ClientId)
                ? LogoutResult.Unreachable
                : await SendLogout(session, cancellationToken);
            if (result == LogoutResult.Unreachable)
            {
                unreachableClients.Add(session.ClientId);
            }

            if (result != LogoutResult.Sent)
            {
                if (session.EndedAt >= DateTime.UtcNow - GiveUpAfter)
                {
                    continue;
                }
                logger.LogError("Giving up on ending a session for {user} at OIDC client {client}: it may still be signed in",
                    session.Username, session.ClientId);
            }
            store.Remove(session.SessionId);
            _failedSessions.Remove(session.SessionId);
        }
    }

    private enum LogoutResult
    {
        Sent,
        /// <summary>The client answered, but not with success. Others may still be accepted.</summary>
        Rejected,
        /// <summary>The client is down, so there's no point trying its other sessions until later.</summary>
        Unreachable
    }

    private async Task<bool> ShouldEnd(OidcSession session)
    {
        if (oidcService.GetBackchannelLogoutUri(session.ClientId) == null)
        {
            // Sessions can't be managed there any more, so end them while we still know how
            logger.LogWarning("OIDC client {client} was removed or no longer has a valid backchannelLogoutUri, " +
                              "ending the session of {user}", session.ClientId, session.Username);
            return true;
        }

        var lifetime = configurationService.GetPluginConfig<OidcConfig>(OidcConstants.PluginName).ClientSessionLifetimeDays;
        lifetime = Math.Clamp(lifetime, 1, MaxLifetimeDays);
        if (session.CreatedAt < DateTime.UtcNow.AddDays(-lifetime))
        {
            return true;
        }

        var identity = new Identity([])
        {
            UserIdentifier = new UserIdentifier(session.UserIdentifier),
            Username = new Username(session.Username),
            AccessTier = Enum.Parse<AccessTier>(session.AccessTier),
            AccessToken = new AccessToken(session.AccessToken),
            ServerIdentifier = new ServerIdentifier(session.ServerIdentifier),
            IsAuthenticated = true
        };
        var currentTier = await accessTierRevalidator.GetCurrentAccessTier(identity);
        if (currentTier != AccessTier.Failure)
        {
            identity.AccessTier = currentTier;
            if (currentTier.ToString() != session.AccessTier)
            {
                // What we fall back to when plex.tv is unavailable, so it mustn't be out of date
                store.SetAccessTier(session.SessionId, currentTier.ToString());
            }
        }

        var access = authValidator.ValidateAuthenticationStatus(
            identity, new ServiceName(oidcService.GetServiceName(session.ClientId)), new ServiceUri("/"));
        if (!access.AccessBlocked && access.LoggedIn)
        {
            return false;
        }
        logger.LogWarning("{user} no longer has access to OIDC client {client}, ending their session",
            session.Username, session.ClientId);
        return true;
    }

    private static Uri ParseUri(string uri)
    {
        return Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
               && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp)
            ? parsed
            : null;
    }

    private async Task<LogoutResult> SendLogout(OidcSession session, CancellationToken cancellationToken)
    {
        var uri = oidcService.GetBackchannelLogoutUri(session.ClientId) ?? ParseUri(session.BackchannelLogoutUri);
        if (uri == null)
        {
            return LogoutResult.Rejected;
        }

        string failure;
        var result = LogoutResult.Unreachable;
        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["logout_token"] = oidcService.CreateLogoutToken(session)
            });
            using var request = new HttpRequestMessage(HttpMethod.Post, uri);
            request.Content = content;
            // The body is of no interest, so don't read however much of it the client cares to send
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                logger.LogInformation("Ended the session for {user} at OIDC client {client}", session.Username, session.ClientId);
                return LogoutResult.Sent;
            }
            if ((int)response.StatusCode is < 500 and not 429)
            {
                result = LogoutResult.Rejected;
            }
            failure = $"status {(int)response.StatusCode}";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            failure = e.Message;
        }

        // Retried every few minutes, so only say so once per session
        if (_failedSessions.Add(session.SessionId))
        {
            logger.LogWarning("Could not end the session for {user} at OIDC client {client}, will keep trying: {failure}",
                session.Username, session.ClientId, failure);
        }
        return result;
    }
}
