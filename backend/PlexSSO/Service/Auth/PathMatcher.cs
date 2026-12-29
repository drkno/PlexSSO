using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PlexSSO.Service.Auth;

/// <summary>
/// Matches the X-PlexSSO-Original-URI request path against the paths of accessControls rules.
///
/// Reverse proxies typically pass the raw request URI (e.g. nginx's $request_uri), and services differ in how they decode
/// and normalize it: one serves "/admin/..;/x" as "/x", another as a page under "/admin". There is no single right
/// reading, so this tries each plausible one and matches if any of them does, or passes through the rule's path on the
/// way ("/admin/../x"). That is safe because a match can only result in a request being blocked, and paths without
/// encoded characters, "..", ";" or "\" only have one reading anyway.
/// </summary>
public class PathMatcher
{
    private const int MaxDecodePasses = 5;
    private static readonly Regex Origin = new(@"^https?://[^/\\?#]*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [Flags]
    private enum Reading
    {
        Plain = 0,
        BackslashSeparates = 1,
        SemicolonStartsParameters = 2,
        TrimsWhitespace = 4,
        EmptySegmentsCount = 8,
        All = 15
    }

    private readonly List<(string[] Segments, bool EmptySegmentsCount)> _readings = [];

    public PathMatcher(string uri)
    {
        var path = Origin.Replace(uri ?? string.Empty, string.Empty).Split('?')[0];
        foreach (var start in new[] { path, path.Split('#')[0] }.Distinct())
        {
            var decoded = start;
            for (var pass = 0; pass <= MaxDecodePasses; pass++)
            {
                AddReadings(decoded);
                var next = Uri.UnescapeDataString(decoded);
                if (next == decoded)
                {
                    break;
                }
                decoded = next;
            }
        }
    }

    private void AddReadings(string path)
    {
        for (var reading = Reading.Plain; reading <= Reading.All; reading++)
        {
            // Skip the ones that wouldn't make a difference
            if (reading.HasFlag(Reading.BackslashSeparates) && !path.Contains('\\')
                || reading.HasFlag(Reading.SemicolonStartsParameters) && !path.Contains(';')
                || reading.HasFlag(Reading.TrimsWhitespace) && !path.Any(char.IsWhiteSpace)
                || reading.HasFlag(Reading.EmptySegmentsCount) && !path.Contains(".."))
            {
                continue;
            }

            var segments = (reading.HasFlag(Reading.BackslashSeparates) ? path.Replace('\\', '/') : path).Split('/');
            for (var i = 0; i < segments.Length; i++)
            {
                if (reading.HasFlag(Reading.SemicolonStartsParameters))
                {
                    segments[i] = segments[i].Split(';')[0];
                }
                if (reading.HasFlag(Reading.TrimsWhitespace))
                {
                    segments[i] = segments[i].Trim();
                }
            }
            _readings.Add((segments, reading.HasFlag(Reading.EmptySegmentsCount)));
        }
    }

    /// <summary>
    /// Whether a rule for this path applies. Rules cover everything below them, but only whole segments: "/admin" covers
    /// "/admin/x" and not "/administrator". Ignores case and trailing slashes.
    /// </summary>
    public bool Matches(string rulePath)
    {
        var rule = (rulePath ?? string.Empty).Trim().Split('/', StringSplitOptions.RemoveEmptyEntries);
        return rule.Length == 0 || _readings.Any(reading => Matches(rule, reading.Segments, reading.EmptySegmentsCount));
    }

    private static bool Matches(string[] rule, string[] segments, bool emptySegmentsCount)
    {
        const int mismatch = -1;
        // For each directory we are inside of, how many of the rule's segments it matches so far
        var matched = new Stack<int>();
        foreach (var segment in segments)
        {
            var current = matched.Count > 0 ? matched.Peek() : 0;
            switch (segment)
            {
                case ".":
                    break;
                case "":
                    if (emptySegmentsCount && matched.Count > 0)
                    {
                        matched.Push(current);
                    }
                    break;
                case "..":
                    matched.TryPop(out _);
                    break;
                default:
                    var next = current != mismatch && string.Equals(segment, rule[current], StringComparison.OrdinalIgnoreCase)
                        ? current + 1
                        : mismatch;
                    if (next == rule.Length)
                    {
                        return true;
                    }
                    matched.Push(next);
                    break;
            }
        }
        return false;
    }
}
