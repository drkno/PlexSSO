using System;
using System.Collections.Generic;
using System.Linq;

namespace PlexSSO.Service.Auth;

/// <summary>
/// Normalizes the X-PlexSSO-Original-URI request path before it is matched against accessControls rules.
///
/// Reverse proxies typically pass the raw, undecoded request URI (e.g. nginx's $request_uri), while the upstream
/// service decodes and normalizes it. Without normalizing here, "/%61dmin", "//admin" or "/x/../admin" would not
/// match a rule for "/admin" but would still be served as "/admin" upstream.
///
/// Normalization errs towards matching more rules (e.g. by decoding repeatedly), as every rule match can only
/// result in a request being blocked.
/// </summary>
public static class PathNormalizer
{
    private const int MaxDecodePasses = 5;

    public static string Normalize(string uri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            return "/";
        }

        // Strip the query string and fragment from the raw URI
        var end = uri.IndexOfAny(['?', '#']);
        var path = end >= 0 ? uri[..end] : uri;

        // Tolerate absolute-form URIs (http://host/path)
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            path = absolute.AbsolutePath;
        }

        for (var i = 0; i < MaxDecodePasses; i++)
        {
            var decoded = Uri.UnescapeDataString(path);
            if (decoded == path)
            {
                break;
            }
            path = decoded;
        }
        path = path.Replace('\\', '/');

        var rawSegments = path.Split('/');
        var segments = new List<string>();
        foreach (var raw in rawSegments)
        {
            // Drop path parameters ("/admin;jsessionid=x") which some servers ignore when routing
            var semicolon = raw.IndexOf(';');
            var segment = (semicolon >= 0 ? raw[..semicolon] : raw).Trim();
            switch (segment)
            {
                case "":
                case ".":
                    continue;
                case "..":
                    if (segments.Count > 0)
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }
                    continue;
                default:
                    segments.Add(segment);
                    break;
            }
        }

        var last = rawSegments.Last();
        var trailingSlash = segments.Count > 0 && (last == "" || last == "." || last == "..");
        return "/" + string.Join('/', segments) + (trailingSlash ? "/" : "");
    }
}
