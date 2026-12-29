using System.Net;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using PlexSSO.Service;

namespace PlexSSO.Test.Service;

public class ProxyHeadersTest
{
    [TestCase("X-Forwarded-Proto", "https", null, null, true)]
    [TestCase("X-Forwarded-Proto", "http", null, null, false)]
    [TestCase("X-Forwarded-Ssl", "on", null, null, true)]
    [TestCase(null, null, null, null, false)]
    // A proxy that only sets the standard header passes on a made up custom one, and the other way round
    [TestCase("X-Forwarded-Proto", "https", "X-Upstream-Protocol", "http", true)]
    [TestCase("X-Upstream-Protocol", "https", "X-Forwarded-Proto", "http", true)]
    // The first proxy handled HTTPS, and reached the second one over HTTP
    [TestCase("X-Forwarded-Proto", "https, http", null, null, true)]
    [TestCase("X-Forwarded-Proto", "http, https", null, null, false)]
    public void IsHttps(string? name, string? value, string? otherName, string? otherValue, bool expected)
    {
        var request = new DefaultHttpContext().Request;
        request.Scheme = "http";
        if (name != null) request.Headers[name] = value;
        if (otherName != null) request.Headers[otherName] = otherValue;

        Assert.That(ForwardedProtocol.IsHttps(request), Is.EqualTo(expected));
    }

    [TestCase("172.18.0.2", "6.6.6.6, 203.0.113.1", "203.0.113.1")]
    [TestCase("::ffff:172.18.0.2", "203.0.113.1", "203.0.113.1")]
    [TestCase("100.100.1.1", "203.0.113.1", "203.0.113.1")]
    [TestCase(null, "203.0.113.1", "203.0.113.1")]
    // Reached directly, so the header is whatever the visitor wants
    [TestCase("198.51.100.7", "203.0.113.1", "198.51.100.7")]
    [TestCase("::ffff:198.51.100.7", "203.0.113.1", "198.51.100.7")]
    // Unknown: limiting the proxy would limit everyone at once
    [TestCase("172.18.0.2", "", null)]
    [TestCase("172.18.0.2", "unknown", null)]
    // One network
    [TestCase("127.0.0.1", "2001:db8:1:2::1", "20010DB800010002")]
    [TestCase("127.0.0.1", "2001:db8:1:2:ffff::9", "20010DB800010002")]
    public void RateLimitClient(string? remote, string forwardedFor, string? expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remote == null ? null : IPAddress.Parse(remote);
        context.Request.Headers["X-Forwarded-For"] = forwardedFor;

        Assert.That(RateLimits.GetClient(context), Is.EqualTo(expected));
    }
}
