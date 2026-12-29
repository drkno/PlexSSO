using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NUnit.Framework;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Service.Auth;
using PlexSSO.Test.Service.Config;

namespace PlexSSO.Test.Service.Auth;

public class AuthenticationValidatorTest
{
    private ILogger<AuthenticationValidator>? _mockLogger;
    private PlexSsoConfig? _config;

    [SetUp]
    public void Setup()
    {
        _mockLogger = Substitute.For<ILogger<AuthenticationValidator>>();

        _config = new PlexSsoConfig()
        {
            ConfigFile = "/config/",
            PluginDirectory = "/app",
            PlexPreferencesFile = null,
            ServerIdentifier = new ServerIdentifier("xxxxxxxx"),
            CookieDomain = ".domain.com",
            DefaultAccessDeniedMessage =
                "Sorry, you were denied access to this page. Contact admin if you think this was an error.",
            AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>()
            {
                {
                    "status", new[]
                    {
                        new PlexSsoConfig.AccessControl()
                        {
                            Path = "/",
                            MinimumAccessTier = AccessTier.Owner,
                            ControlType = PlexSsoConfig.ControlType.Block,
                            BlockMessage = "You do not have permission to access this page.",
                        }
                    }
                }
            }
        };
    }

    [Test]
    [TestCase("/admin", "/admin", true)]
    [TestCase("/admin", "/Admin", true)]
    [TestCase("/admin", "/admin/dashboard", true)]
    [TestCase("/admin", "/admin-dashboard", false)]
    [TestCase("/admin", "/user/admin", false)]
    [TestCase("/admin/", "/admin", true)]
    [TestCase("/admin/", "/admin/dashboard", true)]
    // Encoded / non-normalized forms the upstream service would still route to /admin
    [TestCase("/admin", "/%61dmin", true)]
    [TestCase("/admin", "/%2561dmin", true)]
    [TestCase("/admin", "//admin", true)]
    [TestCase("/admin", "/./admin", true)]
    [TestCase("/admin", "/x/../admin", true)]
    [TestCase("/admin", "/../admin", true)]
    [TestCase("/admin", "/admin;jsessionid=1", true)]
    [TestCase("/admin", "\\admin", true)]
    [TestCase("/admin", "/admin?x=1", true)]
    [TestCase("/admin", "/admin%2Fsettings", true)]
    [TestCase("/admin", "https://status.domain.com/admin", true)]
    [TestCase("/admin", "/administrator", false)]
    [TestCase("/admin", "/user?next=/admin", false)]
    public void Validate_PathMatching_CaseInsensitiveAndSegmentBased(string rulePath, string requestPath, bool shouldMatch)
    {
        var validator = CreateValidator();
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = AccessTier.NormalUser };
        var serviceName = new ServiceName("status");
        var serviceUri = new ServiceUri(requestPath);

        _config!.AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>()
        {
            {
                "status", new[]
                {
                    new PlexSsoConfig.AccessControl()
                    {
                        Path = rulePath,
                        MinimumAccessTier = AccessTier.Owner,
                        ControlType = PlexSsoConfig.ControlType.Block,
                        BlockMessage = "Blocked"
                    }
                }
            }
        };

        var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);

        if (shouldMatch)
        {
            AssertSsoResponse(result, new SsoResponse(
                success: true,
                loggedIn: true,
                blocked: true,
                accessTier: AccessTier.NoAccess,
                status: 403,
                message: "Blocked"
            ));
        }
        else
        {
            AssertSsoResponse(result, new SsoResponse(
                success: true,
                loggedIn: true,
                blocked: false,
                accessTier: AccessTier.NormalUser,
                status: 200,
                message: Constants.DefaultAuthorizedMessage
            ));
        }
    }

    [Test]
    [TestCase("status", "STATUS")]
    [TestCase("Status", "status")]
    [TestCase("Status", "STATUS")]
    public void Validate_ServiceNameMatching_IsCaseInsensitive(string ruleService, string requestService)
    {
        var validator = CreateValidator();
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = AccessTier.NormalUser };

        _config!.AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>
        {
            [ruleService] =
            [
                new PlexSsoConfig.AccessControl
                {
                    Path = "/",
                    MinimumAccessTier = AccessTier.Owner,
                    ControlType = PlexSsoConfig.ControlType.Block,
                    BlockMessage = "Blocked"
                }
            ]
        };

        var result = validator.ValidateAuthenticationStatus(identity, new ServiceName(requestService), new ServiceUri("/"));

        AssertSsoResponse(result, new SsoResponse(
            success: true,
            loggedIn: true,
            blocked: true,
            accessTier: AccessTier.NoAccess,
            status: 403,
            message: "Blocked"
        ));
    }

    [Test]
    public void Validate_NotAuthenticated_ReturnsDefaultAccessDeniedMessage()
    {
        var validator = CreateValidator();
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = false };
        var serviceName = new ServiceName(_config!.AccessControls.Keys.First());
        var serviceUri = new ServiceUri("/");

        var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);

        AssertSsoResponse(result, new SsoResponse(
            success: true,
            loggedIn: false,
            blocked: true,
            accessTier: AccessTier.NoAccess,
            status: 401,
            message: Constants.DefaultLoginRequiredMessage
        ));
    }

    [Test]
    public void Validate_WithNoAccess_CustomControl_ReturnsCustomisedAccessDeniedMessage()
    {
        var validator = CreateValidator();
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = AccessTier.NormalUser };
        var serviceName = new ServiceName(_config!.AccessControls.Keys.First());
        var serviceUri = new ServiceUri("/");

        _config!.AccessControls[serviceName.Value].First().BlockMessage = "Test Access Denied Message";

        var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);

        AssertSsoResponse(result, new SsoResponse(
            success: true,
            loggedIn: true,
            blocked: true,
            accessTier: AccessTier.NoAccess,
            status: 403,
            message: _config!.AccessControls.Values.First().First().BlockMessage
        ));
    }
    
    [Test]
    public void Validate_WithExemptAccess_CustomControl_IsAllowed()
    {
        var validator = CreateValidator();
        var username = new Username("testuser", "testuser@testplace.com");
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, Username = username, AccessTier = AccessTier.NormalUser};
        var serviceName = new ServiceName(_config!.AccessControls.Keys.First());
        var serviceUri = new ServiceUri("/");

        _config!.AccessControls[serviceName.Value].First().BlockMessage = "Test Access Denied Message";
        _config!.AccessControls[serviceName.Value].First().Exempt = [username];

        var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);

        AssertSsoResponse(result, new SsoResponse(
            success: true,
            loggedIn: true,
            blocked: false,
            accessTier: AccessTier.NormalUser,
            status: 200,
            message: Constants.DefaultAuthorizedMessage
        ));
    }

    [Test]
    public void Validate_WithNoAccess_DefaultControl_ReturnsCustomisedAccessDeniedMessage()
    {
        var validator = CreateValidator();
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = AccessTier.NoAccess };
        var serviceName = new ServiceName(""); // empty string to trigger default control
        var serviceUri = new ServiceUri(""); // empty string to trigger default control

        var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);

        AssertSsoResponse(result, new SsoResponse(
            success: true,
            loggedIn: true,
            blocked: true,
            accessTier: AccessTier.NoAccess,
            status: 403,
            message: _config!.DefaultAccessDeniedMessage
        ));
    }

    [Test]
    public void Validate_WithFailure_DefaultControl_ReturnsDefaultAccessDeniedMessage()
    {
        var validator = CreateValidator();
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = AccessTier.Failure };
        var serviceName = new ServiceName(""); // empty string to trigger default control
        var serviceUri = new ServiceUri(""); // empty string to trigger default control

        var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);

        AssertSsoResponse(result, new SsoResponse(
            success: true,
            loggedIn: false,
            blocked: true,
            accessTier: AccessTier.NoAccess,
            status: 401,
            message: Constants.DefaultLoginRequiredMessage
        ));
    }


    [Test]
    [TestCase(AccessTier.NormalUser)]
    [TestCase(AccessTier.HomeUser)]
    [TestCase(AccessTier.Owner)]
    public void Validate_WithAccess_DefaultControl_IsAllowed(AccessTier accessTier)
    {
        var validator = CreateValidator();
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = accessTier };
        var serviceName = new ServiceName("");
        var serviceUri = new ServiceUri("");

        var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);

        AssertSsoResponse(result, new SsoResponse(
            success: true,
            loggedIn: true,
            blocked: false,
            accessTier: accessTier,
            status: 200,
            message: Constants.DefaultAuthorizedMessage
        ));
    }

    [Test]
    [TestCase(new AccessTier[0],
        new[] { AccessTier.NormalUser, AccessTier.HomeUser, AccessTier.Owner })]
    [TestCase(new[] { AccessTier.NormalUser },
        new[] { AccessTier.HomeUser, AccessTier.Owner })]
    [TestCase(new[] { AccessTier.NormalUser, AccessTier.HomeUser },
        new[] { AccessTier.Owner })]
    public void Validate_WithAccess_CustomBlockControl_IsAllowed(AccessTier[] blockedAccessTiers,
        AccessTier[] allowedAccessTiers)
    {
        // NoAccess is permanently blocked
        var allBlockedAccessTiers = blockedAccessTiers.Concat([AccessTier.NoAccess]).ToArray();
        
        var validator = CreateValidator();
        var serviceName = new ServiceName("status");
        var serviceUri = new ServiceUri("/");

        _config!.AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>()
        {
            {
                "status", new[]
                {
                    new PlexSsoConfig.AccessControl()
                    {
                        Path = "/",
                        MinimumAccessTier = allowedAccessTiers.First(),
                        ControlType = PlexSsoConfig.ControlType.Block,
                        BlockMessage = "You do not have permission to access this page.",
                    }
                }
            }
        };

        foreach (var blockedAccessTier in allBlockedAccessTiers)
        {
            var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = blockedAccessTier };
            var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);
            AssertSsoResponse(result, new SsoResponse(
                success: true,
                loggedIn: true,
                blocked: true,
                accessTier: AccessTier.NoAccess,
                status: 403,
                message: _config!.AccessControls.Values.First().First().BlockMessage
            ));
        }

        foreach (var allowedAccessTier in allowedAccessTiers)
        {
            var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = allowedAccessTier };
            var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);
            AssertSsoResponse(result, new SsoResponse(
                success: true,
                loggedIn: true,
                blocked: false,
                accessTier: allowedAccessTier,
                status: 200,
                message: Constants.DefaultAuthorizedMessage
            ));
        }
    }

    [Test]
    [TestCase(new[] { AccessTier.NormalUser },
        new[] { AccessTier.HomeUser, AccessTier.Owner })]
    [TestCase(new[] { AccessTier.NormalUser, AccessTier.HomeUser },
        new[] { AccessTier.Owner })]
    [TestCase(new[] { AccessTier.NormalUser, AccessTier.HomeUser, AccessTier.Owner },
        new AccessTier[0])]
    public void Validate_WithAccess_CustomAllowControl_IsAllowed(AccessTier[] allowedAccessTiers,
        AccessTier[] blockedAccessTiers)
    {
        // NoAccess are permanently blocked
        var allBlockedAccessTiers = blockedAccessTiers.Concat([AccessTier.NoAccess]).ToArray();

        var validator = CreateValidator();
        var serviceName = new ServiceName("status");
        var serviceUri = new ServiceUri("/");

        _config!.AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>()
        {
            {
                "status", new[]
                {
                    new PlexSsoConfig.AccessControl()
                    {
                        Path = "/",
                        MinimumAccessTier = allowedAccessTiers.Last(),
                        ControlType = PlexSsoConfig.ControlType.Allow,
                        BlockMessage = "You do not have permission to access this page.",
                    }
                }
            }
        };

        foreach (var blockedAccessTier in allBlockedAccessTiers)
        {
            var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = blockedAccessTier };
            var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);
            AssertSsoResponse(result, new SsoResponse(
                success: true,
                loggedIn: true,
                blocked: true,
                accessTier: AccessTier.NoAccess,
                status: 403,
                message: blockedAccessTier == AccessTier.NoAccess 
                    ? _config!.DefaultAccessDeniedMessage
                    : _config!.AccessControls.Values.First().First().BlockMessage
            ));
        }

        foreach (var allowedAccessTier in allowedAccessTiers)
        {
            var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = allowedAccessTier };
            var result = validator.ValidateAuthenticationStatus(identity, serviceName, serviceUri);
            AssertSsoResponse(result, new SsoResponse(
                success: true,
                loggedIn: true,
                blocked: false,
                accessTier: allowedAccessTier,
                status: 200,
                message: Constants.DefaultAuthorizedMessage
            ));
        }
    }

    [TestCase("/", true)]
    [TestCase("/admin", false)]
    public void Validate_WithoutAnOriginalUri_StillAppliesRulesForEverything(string rulePath, bool blocked)
    {
        _config!.AccessControls["status"][0].Path = rulePath;
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = AccessTier.NormalUser };

        var result = CreateValidator().ValidateAuthenticationStatus(identity, new ServiceName("status"), null!);

        Assert.That(result.AccessBlocked, Is.EqualTo(blocked));
    }

    [Test]
    public void Validate_RuleWithoutAValidTier_BlocksEveryoneButExemptUsers(
        [Values(null, AccessTier.Failure)] AccessTier? tier, [Values] PlexSsoConfig.ControlType controlType)
    {
        _config!.AccessControls["status"][0].MinimumAccessTier = tier;
        _config!.AccessControls["status"][0].ControlType = controlType;
        _config!.AccessControls["status"][0].Exempt = [new Username("alice")];
        bool IsBlocked(string username) => CreateValidator().ValidateAuthenticationStatus(
            new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = AccessTier.Owner, Username = new Username(username) },
            new ServiceName("status"), new ServiceUri("/")).AccessBlocked;

        Assert.That(IsBlocked("bob"), Is.True);
        Assert.That(IsBlocked("alice"), Is.False);
    }

    // A username can be given up and taken by someone else, an account ID can't
    [TestCase("uuid:account-1", "renamed", "account-1", false)]
    [TestCase("uuid:account-1", "uuid:account-1", "account-2", true)]
    [TestCase("account-1", "renamed", "account-1", true)]
    [TestCase("uuid:", "alice", "account-1", true)]
    [TestCase("alice", "alice", "account-1", false)]
    public void Validate_Exemptions_MatchUsernameOrAccountId(string exemption, string username, string userId, bool blocked)
    {
        _config!.AccessControls["status"][0].Exempt = [new Username(exemption)];
        var identity = new Identity(new List<Claim>())
        {
            IsAuthenticated = true, AccessTier = AccessTier.NormalUser,
            Username = new Username(username), UserIdentifier = new UserIdentifier(userId)
        };

        var result = CreateValidator().ValidateAuthenticationStatus(identity, new ServiceName("status"), new ServiceUri("/"));

        Assert.That(result.AccessBlocked, Is.EqualTo(blocked));
    }

    [Test]
    public void Validate_NullExemptList_IsTreatedAsEmpty()
    {
        _config!.AccessControls["status"][0].Exempt = null!;
        var identity = new Identity(new List<Claim>()) { IsAuthenticated = true, AccessTier = AccessTier.Owner };

        Assert.That(CreateValidator().ValidateAuthenticationStatus(identity, new ServiceName("status"), new ServiceUri("/"))
            .AccessBlocked, Is.False);
        Assert.That(_config.ToString(), Is.Not.Empty);
    }

    private AuthenticationValidator CreateValidator()
    {
        return new AuthenticationValidator(new TestConfigurationService(_config!), _mockLogger);
    }

    private void AssertSsoResponse(SsoResponse expected, SsoResponse actual)
    {
        Assert.That(actual.Success, Is.EqualTo(expected.Success));
        Assert.That(actual.LoggedIn, Is.EqualTo(expected.LoggedIn));
        Assert.That(actual.AccessBlocked, Is.EqualTo(expected.AccessBlocked));
        Assert.That(actual.Tier, Is.EqualTo(expected.Tier));
        Assert.That(actual.Status, Is.EqualTo(expected.Status));
        Assert.That(actual.Message, Is.EqualTo(expected.Message));
    }
}