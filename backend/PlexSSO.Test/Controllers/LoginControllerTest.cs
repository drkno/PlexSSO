using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PlexSSO.Test.Service.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using PlexSSO.Controllers;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Service.Auth;
using PlexSSO.Service.PlexClient;
using PlexSSO.Test.Service.Config;

namespace PlexSSO.Test.Controllers;

public class LoginControllerTest
{
    private readonly IDataProtectionProvider _dataProtection = new EphemeralDataProtectionProvider();
    private readonly PlexPin _pin = new("123", "pin-code");
    private IPlexClient _plexClient;
    private PlexSsoConfig _config;
    private SessionService _sessions;

    [SetUp]
    public void Setup()
    {
        _plexClient = Substitute.For<IPlexClient>();
        _plexClient.GetPlexServerIdentifier().Returns(new ServerIdentifier("test-server"));
        _plexClient.CreateLoginPin().Returns(_pin);
        _plexClient.GetLoginUrl(_pin).Returns("https://app.plex.tv/auth/#!?code=pin-code");
        _plexClient.GetLoginToken(_pin).Returns(new AccessToken("new-token"));
        _plexClient.GetAccessTier(default!, default!).ReturnsForAnyArgs(AccessTier.NormalUser);
        _plexClient.GetUserInfo(default!).ReturnsForAnyArgs(new User("testuser", "Test", "test@example.com", "", "uuid"));
        _config = new PlexSsoConfig();
        _sessions = SessionServiceFactory.Create();
    }

    private LoginController CreateController(string loginCookie = null, bool requireTwoFactor = false, params string[] exempt)
    {
        var authValidator = Substitute.For<IAuthValidator>();
        authValidator.ValidateAuthenticationStatus(default!, default!, default!)
            .ReturnsForAnyArgs(new SsoResponse(true, true, false, AccessTier.NormalUser, 200, ""));
        var services = new ServiceCollection()
            .AddSingleton(Substitute.For<IAuthenticationService>())
            .BuildServiceProvider();
        var controller = new LoginController(NullLogger<LoginController>.Instance, _plexClient, authValidator,
            TwoFactorPolicyFactory.Create(_plexClient, requireTwoFactor, exempt), _sessions,
            new TestConfigurationService(_config), _dataProtection)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };
        if (loginCookie != null)
        {
            controller.Request.Headers.Cookie = loginCookie;
        }
        return controller;
    }

    private async Task<string> StartLogin()
    {
        var controller = CreateController();
        var response = await controller.Start();
        Assert.That(response.Value!.AuthUrl, Does.StartWith("https://app.plex.tv/"));
        var cookie = controller.Response.Headers.SetCookie.ToString();
        Assert.That(cookie, Does.Contain("httponly").And.Contain("samesite=strict").And.Not.Contain("domain="));
        Assert.That(cookie, Does.Not.Contain("pin-code"));
        return cookie.Split(';')[0];
    }

    private async Task<(SsoResponse, LoginController)> CompleteLogin(bool requireTwoFactor = false, params string[] exempt)
    {
        var controller = CreateController(await StartLogin(), requireTwoFactor, exempt);
        return (ResponseOf(await controller.Complete(new LoginPost())), controller);
    }

    private static SsoResponse ResponseOf(ActionResult<SsoResponse> result)
    {
        var objectResult = (ObjectResult)result.Result!;
        var response = (SsoResponse)objectResult.Value!;
        Assert.That(objectResult.StatusCode, Is.EqualTo(response.Status));
        return response;
    }

    [Test]
    public async Task Complete_UsesTheTokenPlexIssuedForThisSignIn()
    {
        var (result, controller) = await CompleteLogin();

        Assert.That(result.Status, Is.EqualTo(200));
        await _plexClient.Received(1).GetAccessTier(Arg.Any<ServerIdentifier>(), new AccessToken("new-token"));
        Assert.That(controller.Response.Headers.SetCookie.ToString(), Does.Contain(Constants.HostCookieName + "="));
    }

    [Test]
    public async Task Complete_BeforeTheUserIsDone_SaysSo()
    {
        _plexClient.GetLoginToken(_pin).Returns((AccessToken)null);
        var controller = CreateController(await StartLogin());

        var result = await controller.Complete(new LoginPost());

        Assert.That(result.Result, Is.InstanceOf<AcceptedResult>());
        await _plexClient.DidNotReceiveWithAnyArgs().GetUserInfo(default!);
    }

    [Test]
    public async Task Complete_WhenPlexIsBrieflyUnavailable_CanBeRetried()
    {
        _plexClient.GetLoginToken(_pin).Returns<AccessToken>(_ => throw new HttpRequestException("down"));

        var result = await CreateController(await StartLogin()).Complete(new LoginPost());

        Assert.That(result.Result, Is.InstanceOf<AcceptedResult>());
    }

    [Test]
    public async Task Complete_WhenExpiredAtPlex_Fails()
    {
        _plexClient.GetLoginToken(_pin)
            .Returns<AccessToken>(_ => throw new HttpRequestException("gone", null, HttpStatusCode.NotFound));

        Assert.That((await CompleteLogin()).Item1.Status, Is.EqualTo(400));
    }

    [TestCase(null)]
    [TestCase(Constants.LoginCookieName + "=forged")]
    public async Task Complete_FromABrowserThatDidNotStartIt_Fails(string cookie)
    {
        var result = await CreateController(cookie).Complete(new LoginPost());

        Assert.That(ResponseOf(result).Status, Is.EqualTo(400));
        await _plexClient.DidNotReceiveWithAnyArgs().GetLoginToken(default!);
    }

    [Test]
    public async Task Complete_WhenAccessCannotBeChecked_Fails_EvenIfAlreadySignedIn()
    {
        _plexClient.GetAccessTier(default!, default!).ReturnsForAnyArgs(AccessTier.Failure);
        var controller = CreateController(await StartLogin());
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(Constants.AccessTokenClaim, "old-token"),
            new Claim(Constants.UsernameClaim, "testuser"),
            new Claim(Constants.AccessTierClaim, "Owner")
        ], "Test"));

        var result = await controller.Complete(new LoginPost());

        await _plexClient.Received(1).GetAccessTier(Arg.Any<ServerIdentifier>(), new AccessToken("new-token"));
        Assert.That(ResponseOf(result).Success, Is.False);
        Assert.That(ResponseOf(result).Status, Is.EqualTo(400));
    }

    [TestCase(false)]
    [TestCase(null)]
    public async Task Login_WhenTwoFactorRequiredButNotConfirmed_IsBlocked(bool? twoFactorEnabled)
    {
        _plexClient.IsTwoFactorEnabled(default!).ReturnsForAnyArgs(twoFactorEnabled);

        var (result, _) = await CompleteLogin(requireTwoFactor: true);

        Assert.That(result.Status, Is.EqualTo(403));
        Assert.That(result.AccessBlocked, Is.True);
        Assert.That(result.LoggedIn, Is.False);
    }

    [Test]
    public async Task Login_WhenTwoFactorRequiredAndEnabled_Succeeds()
    {
        _plexClient.IsTwoFactorEnabled(default!).ReturnsForAnyArgs(true);

        Assert.That((await CompleteLogin(requireTwoFactor: true)).Item1.Status, Is.EqualTo(200));
    }

    [TestCase("testuser", 200)]
    [TestCase("uuid:UUID", 200)]
    [TestCase("uuid", 403)]
    [TestCase("uuid:testuser", 403)]
    public async Task Login_TwoFactorExemptions_MatchUsernameOrAccountId(string exemption, int status)
    {
        _plexClient.IsTwoFactorEnabled(default!).ReturnsForAnyArgs(false);

        Assert.That((await CompleteLogin(requireTwoFactor: true, exemption)).Item1.Status, Is.EqualTo(status));
    }
}
