using System;
using System.Linq;
using Microsoft.AspNetCore.Http;
using PlexSSO.Model;

namespace PlexSSO.Service;

/// <summary>
/// Whether the browser used HTTPS, as reported by the reverse proxy. Without a proxy anyone can send these headers, but
/// that only affects the response to the sender.
/// </summary>
public static class ForwardedProtocol
{
    private static readonly string[] Headers =
    [
        Constants.UpstreamProtocolHeader,
        Constants.ForwardedProtoHeader,
        Constants.FrontEndHttpsHeader,
        Constants.ForwardedProtocolHeader,
        Constants.ForwardedSslHeader,
        Constants.UrlSchemeHeader
    ];

    public static bool IsHttps(HttpRequest request)
    {
        // Any of them will do: a proxy that only sets one passes on whatever the client sent as the others
        return request.IsHttps || Headers.Any(header => IsHttps(request.Headers[header].ToString()));
    }

    private static bool IsHttps(string value)
    {
        // With several proxies this can be a list, starting with what the browser used
        return value.Split(',')[0].Trim().ToLowerInvariant() is "on" or "https";
    }
}
