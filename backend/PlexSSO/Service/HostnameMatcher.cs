using System;
using Microsoft.AspNetCore.Http;

namespace PlexSSO.Service
{
    public static class HostnameMatcher
    {
        /// <summary>
        /// Whether a redirect target is exactly the host of a service's configured public URL. Partial matches must not
        /// count: access rules are looked up by the requested subdomain, so if "r.example.com" matched
        /// "overseerr.example.com" the rules for "overseerr" would never be checked.
        /// </summary>
        /// <param name="publicHostname">The configured URL, e.g. "https://overseerr.example.com"</param>
        /// <param name="requestedHost">The redirect target, as "host" or "host:port"</param>
        public static bool Matches(string publicHostname, string requestedHost)
        {
            if (string.IsNullOrWhiteSpace(requestedHost)
                || !Uri.TryCreate(publicHostname, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return false;
            }

            var requested = new HostString(requestedHost);

            // Case-sensitive for defense in depth; Uri has already lower-cased the configured host.
            if (!string.Equals(uri.IdnHost, requested.Host, StringComparison.Ordinal))
            {
                return false;
            }

            // Reverse proxies often drop the port from the Host header, so only compare it when there is one
            return requested.Port == null || requested.Port == uri.Port;
        }
    }
}
