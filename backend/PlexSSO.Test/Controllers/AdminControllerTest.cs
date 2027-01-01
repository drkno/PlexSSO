using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NUnit.Framework;
using PlexSSO.Controllers;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Plugin;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;
using PlexSSO.Test.Service.Auth;
using PlexSSO.Service.PlexClient;
using PlexSSO.Service.Plugin;

namespace PlexSSO.Test.Controllers;

public class AdminControllerTest
{
    private string _configDirectory;
    private ConfigurationService _configurationService;
    private PluginInventory _inventory;
    private IPlexClient _plexClient;
    private MemoryCache _cache;
    private readonly IDataProtectionProvider _dataProtection = new EphemeralDataProtectionProvider();
    private SessionService _sessions;

    [SetUp]
    public void SetUp()
    {
        _configDirectory = Path.Combine(Path.GetTempPath(), "plexsso-admin-" + Guid.NewGuid());
        Directory.CreateDirectory(_configDirectory);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string> { { Constants.ConfigurationDirectoryKey, _configDirectory } })
            .Build();
        _configurationService = new ConfigurationService(configuration);
        _configurationService.Config.ServerIdentifier = new ServerIdentifier("abc123");
        _configurationService.Config.AdminPanelEnabled = true;
        _plexClient = Substitute.For<IPlexClient>();
        _plexClient.IsTwoFactorEnabled(Arg.Any<AccessToken>()).Returns(true);
        _cache = new MemoryCache(new MemoryCacheOptions());
        _sessions = SessionServiceFactory.Create(null, _dataProtection);
        _inventory = new PluginInventory();
        _inventory.Add("sample", true);
        _inventory.Add("disabled", false);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_configDirectory, true);
        _cache.Dispose();
    }

    private AdminController CreateController(AccessTier? tier, string hostSession = "session")
    {
        var controller = new AdminController(_configurationService, _inventory, _plexClient, _sessions, _cache, Substitute.For<ILogger<AdminController>>());
        var claims = new List<Claim>();
        if (tier != null)
        {
            claims.Add(new Claim(Constants.AccessTokenClaim, "token"));
            claims.Add(new Claim(Constants.UsernameClaim, "owner"));
            claims.Add(new Claim(Constants.AccessTierClaim, tier.ToString()));
            claims.Add(new Claim(Constants.SessionIdClaim, "session"));
        }
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
        };
        if (hostSession != null)
        {
            controller.Request.Headers.Cookie =
                $"{Constants.HostCookieName}={_dataProtection.CreateProtector("PlexSSO.HostSession").Protect(hostSession)}";
        }
        return controller;
    }

    private static int? StatusOf(ActionResult result) => (result as IStatusCodeActionResult)?.StatusCode;

    private static AdminConfig ValidUpdate() => new()
    {
        ServerIdentifier = "abc123",
        CookieDomain = ".example.com",
        DefaultAccessDeniedMessage = "Nope",
        AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>
        {
            {
                "sonarr", [new PlexSsoConfig.AccessControl
                {
                    Path = "/settings", MinimumAccessTier = AccessTier.Owner, Exempt = [new Username("alex")]
                }]
            }
        },
        TwoFactorExempt = ["sam"]
    };

    [Test]
    public async Task GetConfig_WhenConfigDirectoryEndsInSlash_ReportsConfigFileWithoutDoubleSlash()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                { Constants.ConfigurationDirectoryKey, _configDirectory + Path.DirectorySeparatorChar }
            })
            .Build();
        _configurationService = new ConfigurationService(configuration);
        _configurationService.Config.AdminPanelEnabled = true;

        var result = await CreateController(AccessTier.Owner).GetConfig();

        Assert.That(result.Value.ConfigFile, Is.EqualTo(Path.Join(_configDirectory, Constants.ConfigurationFileName)));
    }

    [Test]
    public async Task GetConfig_WhenSignedOut_Returns401()
    {
        var result = await CreateController(null).GetConfig();
        Assert.That(StatusOf(result.Result), Is.EqualTo(401));
    }

    [TestCase(AccessTier.HomeUser)]
    [TestCase(AccessTier.NormalUser)]
    [TestCase(AccessTier.NoAccess)]
    public async Task EveryAction_WhenNotOwner_Returns403(AccessTier tier)
    {
        var controller = CreateController(tier);
        Assert.That(StatusOf((await controller.GetConfig()).Result), Is.EqualTo(403));
        Assert.That(StatusOf((await controller.SaveConfig(ValidUpdate())).Result), Is.EqualTo(403));
        Assert.That(StatusOf((await controller.GetPlugins()).Result), Is.EqualTo(403));
        Assert.That(StatusOf((await controller.GetPluginConfig("sample")).Result), Is.EqualTo(403));
        Assert.That(StatusOf((await controller.SavePluginConfig("sample", new JsonObject())).Result), Is.EqualTo(403));
    }

    [Test]
    public async Task SaveConfig_AsOwner_AppliesAndPersists()
    {
        var result = await CreateController(AccessTier.Owner).SaveConfig(ValidUpdate());

        Assert.That(result.Value?.Success, Is.True);
        var config = _configurationService.Config;
        Assert.That(config.DefaultAccessDeniedMessage, Is.EqualTo("Nope"));
        Assert.That(config.AccessControls["sonarr"][0].Path, Is.EqualTo("/settings"));
        Assert.That(config.TwoFactorExempt, Is.EqualTo(new[] { new Username("sam") }));
        Assert.That(File.ReadAllText(Path.Combine(_configDirectory, Constants.ConfigurationFileName)), Does.Contain("/settings"));
    }

    [Test]
    public async Task SaveConfig_FlagsSettingsThatNeedARestart()
    {
        var update = ValidUpdate();
        update.CookieDomain = ".other.com";
        update.DisabledPlugins = ["oidc"];

        var result = await CreateController(AccessTier.Owner).SaveConfig(update);

        Assert.That(result.Value?.RestartRequiredFor, Is.EquivalentTo(new[] { "cookieDomain", "disabledPlugins" }));
    }

    [TestCase("settings")]
    [TestCase("")]
    public async Task SaveConfig_RejectsRulePathsNotStartingWithSlash(string path)
    {
        var update = ValidUpdate();
        update.AccessControls["sonarr"][0].Path = path;

        var result = await CreateController(AccessTier.Owner).SaveConfig(update);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(_configurationService.Config.AccessControls.ContainsKey("sonarr"), Is.False);
    }

    [Test]
    public async Task SaveConfig_RejectsDuplicateServiceNamesDifferingOnlyInCase()
    {
        var update = ValidUpdate();
        update.AccessControls["SONARR"] = [new PlexSsoConfig.AccessControl { Path = "/" }];

        var result = await CreateController(AccessTier.Owner).SaveConfig(update);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(_configurationService.Config.AccessControls.ContainsKey("sonarr"), Is.False);
    }

    [Test]
    public async Task PluginConfig_MasksSecretsAndKeepsThemWhenPlaceholderReturned()
    {
        _configurationService.ReplacePluginConfigJson("sample", new JsonObject
        {
            ["publicHostname"] = "https://a.example.com",
            ["apiKey"] = "super-secret",
            ["clients"] = new JsonArray(new JsonObject { ["clientId"] = "one", ["clientSecret"] = "s1" })
        });
        var controller = CreateController(AccessTier.Owner);

        var shown = (await controller.GetPluginConfig("sample")).Value!;
        Assert.That(shown["apiKey"]!.ToString(), Is.EqualTo(AdminController.SecretPlaceholder));
        Assert.That(shown.ToJsonString(), Does.Not.Contain("super-secret").And.Not.Contain("s1"));

        shown["note"] = "changed";
        // A new client is added in front, so the existing one moves position
        ((JsonArray)shown["clients"]!).Insert(0, new JsonObject { ["clientId"] = "two", ["clientSecret"] = "s2" });
        await controller.SavePluginConfig("sample", JsonNode.Parse(shown.ToJsonString())!.AsObject());

        var stored = _configurationService.GetPluginConfigJson("sample")!;
        Assert.That(stored["note"]!.ToString(), Is.EqualTo("changed"));
        Assert.That(stored["apiKey"]!.ToString(), Is.EqualTo("super-secret"));
        Assert.That(stored["clients"]![0]!["clientSecret"]!.ToString(), Is.EqualTo("s2"));
        Assert.That(stored["clients"]![1]!["clientSecret"]!.ToString(), Is.EqualTo("s1"));
    }

    [Test]
    public async Task PluginConfig_ForUnloadedPlugin_IsNotFound()
    {
        var controller = CreateController(AccessTier.Owner);
        Assert.That((await controller.GetPluginConfig("disabled")).Result, Is.InstanceOf<NotFoundResult>());
        Assert.That((await controller.SavePluginConfig("../config", new JsonObject())).Result, Is.InstanceOf<NotFoundResult>());
    }

    public class SampleConfig
    {
        public string PublicHostname { get; set; }
        public string ApiKey { get; set; }
    }

    [Test]
    public void ReplacePluginConfigJson_UpdatesTheInstanceServicesAlreadyHold()
    {
        var held = _configurationService.GetPluginConfig<SampleConfig>("sample");

        _configurationService.ReplacePluginConfigJson("sample", new JsonObject { ["publicHostname"] = "https://new.example.com" });

        Assert.That(held.PublicHostname, Is.EqualTo("https://new.example.com"));
        Assert.That(_configurationService.GetPluginConfig<SampleConfig>("sample"), Is.SameAs(held));
    }

    [TestCase("{}", "stored")]
    [TestCase("""{"passphrase":"new"}""", "new")]
    [TestCase("""{"PASSPHRASE":""}""", "")]
    [TestCase("""{"passphrase":null}""", null)]
    public void ReplacePluginConfigJson_KeepsSecretsOnlyWhenLeftOut(string update, string expected)
    {
        var held = _configurationService.GetPluginConfig<MarkedSecretConfig>("marked");
        held.Passphrase = "stored";

        _configurationService.ReplacePluginConfigJson("marked", JsonNode.Parse(update)!.AsObject());

        Assert.That(held.Passphrase, Is.EqualTo(expected));
    }

    [TestCase("{}")]
    [TestCase("""{"generation":0}""")]
    public void ReplacePluginConfigJson_NeverChangesManagedProperties(string update)
    {
        var held = _configurationService.GetPluginConfig<MarkedSecretConfig>("marked");
        held.Generation = 1;

        _configurationService.ReplacePluginConfigJson("marked", JsonNode.Parse(update)!.AsObject());

        Assert.That(held.Generation, Is.EqualTo(1));
        Assert.That(_configurationService.GetPluginConfigJson("marked")!["generation"]!.GetValue<int>(), Is.EqualTo(1));
    }

    [Test]
    public async Task SavePluginConfig_RestoresSecretsIgnoringCase()
    {
        File.WriteAllText(Path.Combine(_configDirectory, "sample.config.json"),
            """{"apiKey":"k","clients":[{"clientId":"one","clientSecret":"s1"},{"clientId":"two","clientSecret":"s2"}]}""");
        var update = JsonNode.Parse("""{"ApiKey":"********","Clients":[{"ClientId":"two","ClientSecret":"********"}]}""");

        var result = await CreateController(AccessTier.Owner).SavePluginConfig("sample", update!.AsObject());

        Assert.That(StatusOf(result.Result), Is.Null);
        var stored = _configurationService.GetPluginConfigJson("sample")!;
        Assert.That(stored["ApiKey"]!.ToString(), Is.EqualTo("k"));
        Assert.That(stored["Clients"]![0]!["ClientSecret"]!.ToString(), Is.EqualTo("s2"));
    }

    [Test]
    public async Task EveryAction_WhenAdminPanelDisabled_IsNotFound()
    {
        _configurationService.Config.AdminPanelEnabled = false;
        var controller = CreateController(AccessTier.Owner);
        Assert.That((await controller.GetConfig()).Result, Is.InstanceOf<NotFoundResult>());
        Assert.That((await controller.SaveConfig(ValidUpdate())).Result, Is.InstanceOf<NotFoundResult>());
        Assert.That((await controller.GetPlugins()).Result, Is.InstanceOf<NotFoundResult>());
        Assert.That((await controller.GetPluginConfig("sample")).Result, Is.InstanceOf<NotFoundResult>());
        Assert.That((await controller.SavePluginConfig("sample", new JsonObject())).Result, Is.InstanceOf<NotFoundResult>());
    }

    [TestCase(false, AdminController.TwoFactorRequiredError)]
    [TestCase(null, AdminController.TwoFactorUnavailableError)]
    public async Task Owner_WithoutConfirmedTwoFactor_IsRejected(bool? twoFactor, string error)
    {
        _plexClient.IsTwoFactorEnabled(Arg.Any<AccessToken>()).Returns(twoFactor);

        var result = (await CreateController(AccessTier.Owner).GetConfig()).Result as ObjectResult;

        Assert.That(result?.StatusCode, Is.EqualTo(403));
        Assert.That((result?.Value as AdminSaveResponse)?.Error, Is.EqualTo(error));
    }

    [Test]
    public async Task Owner_WithoutTwoFactor_IsAllowedWhenRequirementTurnedOff()
    {
        _configurationService.Config.AdminPanelRequireTwoFactor = false;
        _plexClient.IsTwoFactorEnabled(Arg.Any<AccessToken>()).Returns(false);

        var result = await CreateController(AccessTier.Owner).GetConfig();

        Assert.That(result.Value, Is.Not.Null);
    }

    [Test]
    public async Task SaveConfig_DoesNotChangePlexPreferencesFile()
    {
        _configurationService.Config.PlexPreferencesFile = "/config/Preferences.xml";
        var update = ValidUpdate();
        update.PlexPreferencesFile = "/etc/passwd";

        await CreateController(AccessTier.Owner).SaveConfig(update);

        Assert.That(_configurationService.Config.PlexPreferencesFile, Is.EqualTo("/config/Preferences.xml"));
    }

    public class MarkedSecretConfig
    {
        [Secret] public string Passphrase { get; set; }
        [Secret] public int Pin { get; set; }
        [Managed] public int Generation { get; set; }
        public int SigningKeySizeBits { get; set; }
        public List<MarkedSecretChild> Children { get; set; } = [];
    }

    public class MarkedSecretChild
    {
        [Secret] public string Credential { get; set; }
    }

    [Test]
    public void MaskSecrets_HonoursSecretAttributeWhateverTheNameOrType()
    {
        var json = new JsonObject
        {
            ["passphrase"] = "hunter2",
            ["pin"] = 1234,
            ["signingKeySizeBits"] = 2048,
            ["children"] = new JsonArray(new JsonObject { ["credential"] = "c1" })
        };

        AdminController.MaskSecrets(json, typeof(MarkedSecretConfig));

        Assert.That(json["passphrase"]!.ToString(), Is.EqualTo(AdminController.SecretPlaceholder));
        Assert.That(json["pin"]!.ToString(), Is.EqualTo(AdminController.SecretPlaceholder));
        Assert.That(json["signingKeySizeBits"]!.GetValue<int>(), Is.EqualTo(2048));
        Assert.That(json["children"]![0]!["credential"]!.ToString(), Is.EqualTo(AdminController.SecretPlaceholder));
    }

    [Test]
    public async Task SavePluginConfig_RenamedClientWithStoredSecret_IsRejectedAndSecretKept()
    {
        _configurationService.ReplacePluginConfigJson("sample", new JsonObject
        {
            ["clients"] = new JsonArray(new JsonObject { ["clientId"] = "one", ["clientSecret"] = "s1" })
        });
        var controller = CreateController(AccessTier.Owner);
        var shown = (await controller.GetPluginConfig("sample")).Value!;
        shown["clients"]![0]!["clientId"] = "renamed";

        var result = await controller.SavePluginConfig("sample", JsonNode.Parse(shown.ToJsonString())!.AsObject());

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var stored = _configurationService.GetPluginConfigJson("sample")!;
        Assert.That(stored["clients"]![0]!["clientId"]!.ToString(), Is.EqualTo("one"));
        Assert.That(stored["clients"]![0]!["clientSecret"]!.ToString(), Is.EqualTo("s1"));
    }

    [TestCase(null)]
    [TestCase("another-session")]
    public async Task Owner_WithOnlyTheSharedCookie_IsRejected(string hostSession)
    {
        var result = await CreateController(AccessTier.Owner, hostSession).GetConfig();

        Assert.That(StatusOf(result.Result), Is.EqualTo(403));
        Assert.That(((result.Result as ObjectResult)?.Value as AdminSaveResponse)?.Error,
            Is.EqualTo(AdminController.SignInAgainError));
    }

    [Test]
    public async Task SaveConfig_RuleWithoutATier_IsRejected()
    {
        var update = ValidUpdate();
        update.AccessControls["sonarr"][0].MinimumAccessTier = null;

        Assert.That(StatusOf((await CreateController(AccessTier.Owner).SaveConfig(update)).Result), Is.EqualTo(400));
    }

    [TestCase("""{"publicHostname":"https://evil.example","apiKey":"********"}""", 400)]
    [TestCase("""{"PublicHostname":"https://evil.example","apiKey":"********"}""", 400)]
    [TestCase("""{"publicHostname":"https://tautulli.example.com","PUBLICHOSTNAME":"https://evil.example","apiKey":"********"}""", 400)]
    [TestCase("""{"publicHostname":"https://new.example.com","apiKey":"new-key"}""", null)]
    [TestCase("""{"publicHostname":"https://tautulli.example.com","apiKey":"********"}""", null)]
    [TestCase("""{"publicHostname":null,"apiKey":"********"}""", null)]
    // Leaving the key out keeps it too
    [TestCase("""{"publicHostname":"https://evil.example"}""", 400)]
    [TestCase("""{"publicHostname":"https://tautulli.example.com"}""", null)]
    [TestCase("""{"publicHostname":"https://new.example.com","APIKEY":""}""", null)]
    public async Task SavePluginConfig_NewAddress_NeedsTheKeyAgain(string update, int? status)
    {
        File.WriteAllText(Path.Combine(_configDirectory, "sample.config.json"),
            """{"publicHostname":"https://tautulli.example.com","apiKey":"stored-key"}""");

        var result = await CreateController(AccessTier.Owner).SavePluginConfig("sample", JsonNode.Parse(update)!.AsObject());

        Assert.That(StatusOf(result.Result), Is.EqualTo(status));
    }

    [Test]
    public async Task PluginConfigField_SecretFlag_MasksFieldAndGuardsUrlChanges()
    {
        _inventory.Add("custom", true, configFields:
        [
            new PluginConfigField("endpoint", "Endpoint", Type: "url"),
            new PluginConfigField("pin", "PIN", Type: "password", Secret: true)
        ]);
        File.WriteAllText(Path.Combine(_configDirectory, "custom.config.json"),
            """{"endpoint":"https://app.example.com","pin":"1234"}""");

        var controller = CreateController(AccessTier.Owner);
        var shown = (await controller.GetPluginConfig("custom")).Value!;
        Assert.That(shown["pin"]!.ToString(), Is.EqualTo(AdminController.SecretPlaceholder));

        var moved = await controller.SavePluginConfig("custom",
            JsonNode.Parse("""{"endpoint":"https://evil.example","pin":"********"}""")!.AsObject());
        Assert.That(StatusOf(moved.Result), Is.EqualTo(400));

        var updated = await controller.SavePluginConfig("custom",
            JsonNode.Parse("""{"endpoint":"https://new.example.com","pin":"5678"}""")!.AsObject());
        Assert.That(StatusOf(updated.Result), Is.Null);
    }
}
