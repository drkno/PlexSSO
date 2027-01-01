#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;
using PlexSSO.Model;
using PlexSSO.Service.Config;

namespace PlexSSO.Test.Service.Config;

public class ConfigurationServiceTest
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private string _directory;
    private string ConfigFile => Path.Combine(_directory, "config.json");

    [SetUp]
    public void Setup() => _directory = Directory.CreateTempSubdirectory("plexsso-config-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_directory, true);

    private ConfigurationService Load() => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string> { [Constants.ConfigurationDirectoryKey] = _directory })
        .Build());

    [Test]
    public void Save_ReplacesTheFilePrivatelyAndLeavesNothingBehind()
    {
        var service = Load();
        service.Config.CookieDomain = ".saved.example.com";
        service.SaveConfig();

        Assert.That(Load().Config.CookieDomain, Is.EqualTo(".saved.example.com"));
        Assert.That(Directory.GetFileSystemEntries(_directory).Select(Path.GetFileName), Is.EqualTo(new[] { "config.json" }));
        if (!OperatingSystem.IsWindows())
        {
            Assert.That(File.GetUnixFileMode(ConfigFile), Is.EqualTo(OwnerOnly));
        }
    }

    [Test]
    [UnsupportedOSPlatform("windows")]
    [Platform(Exclude = "Win")]
    public void Save_WhenTheFileIsALink_UpdatesWhatItPointsTo()
    {
        var target = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, "elsewhere")).FullName, "real.json");
        File.WriteAllText(target, "{}");
        File.CreateSymbolicLink(ConfigFile, target);

        var service = Load();
        service.Config.CookieDomain = ".linked.example.com";
        service.SaveConfig();

        Assert.That(new FileInfo(ConfigFile).LinkTarget, Is.EqualTo(target));
        Assert.That(File.ReadAllText(target), Does.Contain(".linked.example.com"));
        Assert.That(File.GetUnixFileMode(target), Is.EqualTo(OwnerOnly));
    }

    [Test]
    [UnsupportedOSPlatform("windows")]
    [Platform(Exclude = "Win")]
    public void Save_WhenTheFileCannotBeReplaced_OverwritesIt()
    {
        if (Environment.IsPrivilegedProcess)
        {
            Assert.Ignore("Permissions don't stop root");
        }
        var service = Load();
        // Shorter than what it replaces, so anything left over would show
        service.Config.DefaultAccessDeniedMessage = new string('x', 500);
        service.SaveConfig();
        service.Config.DefaultAccessDeniedMessage = "";
        service.Config.CookieDomain = ".overwritten.example.com";
        File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            service.SaveConfig();
        }
        finally
        {
            File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.That(File.GetUnixFileMode(ConfigFile), Is.EqualTo(OwnerOnly));
        Assert.That(Load().Config.CookieDomain, Is.EqualTo(".overwritten.example.com"));
    }
}
