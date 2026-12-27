using NUnit.Framework;
using PlexSSO.Service;

namespace PlexSSO.Test.Service;

public class HostnameMatcherTest
{
    [TestCase("https://overseerr.example.com", "overseerr.example.com")]
    [TestCase("https://overseerr.example.com/", "overseerr.example.com")]
    [TestCase("https://overseerr.example.com/base", "overseerr.example.com")]
    [TestCase("https://Overseerr.example.com", "overseerr.example.com")]
    [TestCase("https://overseerr.example.com", "overseerr.example.com:443")]
    [TestCase("https://overseerr.example.com:8443", "overseerr.example.com:8443")]
    [TestCase("https://overseerr.example.com:8443", "overseerr.example.com")]
    public void Matches_SameHost(string publicHostname, string requestedHost)
    {
        Assert.That(HostnameMatcher.Matches(publicHostname, requestedHost), Is.True);
    }

    [TestCase("https://overseerr.example.com", "r.example.com")]
    [TestCase("https://overseerr.example.com", "seerr.example.com")]
    [TestCase("https://overseerr.example.com", "overseerr.example.co")]
    [TestCase("https://overseerr.example.com", "my-overseerr.example.com")]
    [TestCase("https://overseerr.example.com", "OVERSEERR.example.com")]
    [TestCase("https://Overseerr.example.com", "Overseerr.example.com")]
    [TestCase("https://overseerr.example.com:8443", "overseerr.example.com:9443")]
    [TestCase("https://example.com/r.example.com", "r.example.com")]
    [TestCase("overseerr.example.com", "overseerr.example.com")]
    [TestCase("ftp://overseerr.example.com", "overseerr.example.com")]
    [TestCase("https://overseerr.example.com", "")]
    [TestCase("", "overseerr.example.com")]
    [TestCase(null, "overseerr.example.com")]
    public void DoesNotMatch_AnythingElse(string? publicHostname, string requestedHost)
    {
        Assert.That(HostnameMatcher.Matches(publicHostname!, requestedHost), Is.False);
    }
}
