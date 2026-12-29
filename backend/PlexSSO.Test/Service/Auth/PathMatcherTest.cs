using System;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using PlexSSO.Service.Auth;

namespace PlexSSO.Test.Service.Auth;

public class PathMatcherTest
{
    // Each of these is a page under /admin to some web server
    [TestCase("/admin/index.php/%252e%252e/%252e%252e/x")]
    [TestCase("/admin/%252e%252e/foo")]
    [TestCase("/admin/%2e%2e/foo")]
    [TestCase("/admin/../foo")]
    [TestCase("/admin/..%5cfoo")]
    [TestCase("/admin/..\\foo")]
    [TestCase("/admin/..;/foo")]
    [TestCase("/admin/..;x=1/foo")]
    [TestCase("/admin/..%3b/foo")]
    [TestCase("/admin/%20../foo")]
    [TestCase("/foo#/../admin")]
    [TestCase("/foo/../admin/..;/x")]
    [TestCase("/foo/..;/admin")]
    [TestCase("/foo/%252e%252e/admin")]
    [TestCase("/%61dmin/..%252fx")]
    [TestCase("https://host/admin/..%5cfoo")]
    [TestCase("HTTP://host:80\\admin")]
    public void Matches_WhateverTheServerMakesOfIt(string uri)
    {
        Assert.That(new PathMatcher(uri).Matches("/admin"), Is.True);
    }

    [Test]
    public void Matches_ServersThatCountEmptySegments()
    {
        Assert.That(new PathMatcher("/x//../admin").Matches("/x/admin"), Is.True);
        Assert.That(new PathMatcher("/x//../admin").Matches("/admin"), Is.True);
    }

    [TestCase("/")]
    [TestCase("/administrator")]
    [TestCase("/foo/admin")]
    [TestCase("/foo?next=/admin")]
    [TestCase("/foo/%2e/admin")]
    [TestCase("/movie/some%20title;x/admin")]
    [TestCase("/foo/../bar")]
    [TestCase("https://host/")]
    [TestCase("https://host")]
    [TestCase("")]
    [TestCase(null)]
    public void DoesNotMatch_OtherPages(string? uri)
    {
        Assert.That(new PathMatcher(uri!).Matches("/admin"), Is.False);
    }

    [TestCase("/admin/", "/admin", true)]
    [TestCase("/admin/", "/admin/x", true)]
    [TestCase("/admin/", "/administrator", false)]
    [TestCase("/a/b", "/a", false)]
    [TestCase("/a/b", "/a/b/c", true)]
    [TestCase("/", "/anything", true)]
    [TestCase("/", "", true)]
    [TestCase(null, "/anything", true)]
    public void RulePaths_IgnoreTrailingSlashes(string? rule, string uri, bool expected)
    {
        Assert.That(new PathMatcher(uri).Matches(rule!), Is.EqualTo(expected));
    }

    [Test]
    public void HugePaths_AreStillQuick()
    {
        var uri = string.Concat(Enumerable.Repeat("/a", 8000)) + string.Concat(Enumerable.Repeat("/%252e%252e;/ x\\", 3000));
        var timer = Stopwatch.StartNew();

        Assert.That(new PathMatcher(uri).Matches("/admin"), Is.False);

        Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
    }
}
