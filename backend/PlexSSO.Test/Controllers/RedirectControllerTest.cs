using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NUnit.Framework;
using System;
using System.Security.Claims;
using PlexSSO.Controllers;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Service;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;

namespace PlexSSO.Test.Controllers;

public class RedirectControllerTest
{
    private static RedirectController CreateController(ITokenService? tokenService = null,
                                                       IAuthValidator? authValidator = null,
                                                       bool authenticated = false)
    {
        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.Config.Returns(new PlexSsoConfig { CookieDomain = ".example.com" });
        var controller = new RedirectController(
            configurationService,
            tokenService == null ? new List<ITokenService>() : new List<ITokenService> { tokenService },
            authValidator ?? Substitute.For<IAuthValidator>(),
            Substitute.For<ILogger<RedirectController>>());
        var httpContext = new DefaultHttpContext();
        if (authenticated)
        {
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(Constants.AccessTokenClaim, "plex-token"),
                new Claim(Constants.UsernameClaim, "user"),
                new Claim(Constants.AccessTierClaim, "NormalUser"),
            }, "Test"));
        }
        httpContext.Request.Host = new HostString("login.example.com");
        httpContext.Request.Scheme = "https";
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        return controller;
    }

    [TestCase("sonarr")]
    [TestCase("your-2021")]
    [TestCase("a")]
    public void IsValidSubdomain_AcceptsDnsLabels(string subdomain)
    {
        Assert.That(RedirectController.IsValidSubdomain(subdomain), Is.True);
    }

    [TestCase("evil.com#")]
    [TestCase("evil.com?")]
    [TestCase("evil.com")]
    [TestCase("user@evil")]
    [TestCase("-sonarr")]
    [TestCase("")]
    [TestCase(null)]
    public void IsValidSubdomain_RejectsAnythingElse(string? subdomain)
    {
        Assert.That(RedirectController.IsValidSubdomain(subdomain!), Is.False);
    }

    [Test]
    public async Task Get_WithHostEscapingSubdomain_DoesNotRedirect()
    {
        var controller = CreateController();

        var result = await controller.Get("evil.com#");

        Assert.That(result.Success, Is.False);
        Assert.That(controller.Response.StatusCode, Is.EqualTo(400));
        Assert.That(controller.Response.Headers.ContainsKey("Location"), Is.False);
    }

    [Test]
    public async Task Get_WithValidSubdomain_RedirectsWithinDomain()
    {
        var controller = CreateController();

        await controller.Get("sonarr/calendar");

        Assert.That(controller.Response.StatusCode, Is.EqualTo(302));
        Assert.That(controller.Response.Headers["Location"].ToString(),
            Is.EqualTo("https://sonarr.example.com/calendar"));
    }

    private static ITokenService MatchingTokenService()
    {
        var tokenService = Substitute.For<ITokenService>();
        tokenService.Matches(Arg.Any<(Protocol, string, string)>()).Returns(true);
        tokenService.GetServiceToken(Arg.Any<Identity>()).Returns(
            new AuthenticationToken("svc", "secret", DateTimeOffset.Now.AddDays(1), "/home"));
        return tokenService;
    }

    private static IAuthValidator ValidatorReturning(bool blocked)
    {
        var validator = Substitute.For<IAuthValidator>();
        validator.ValidateAuthenticationStatus(Arg.Any<Identity>(), Arg.Any<ServiceName>(), Arg.Any<ServiceUri>())
            .Returns(new SsoResponse(true, true, blocked, AccessTier.NormalUser, blocked ? 403 : 200, ""));
        return validator;
    }

    [Test]
    public async Task Get_NotAuthenticated_DoesNotMintServiceToken()
    {
        var tokenService = MatchingTokenService();
        var controller = CreateController(tokenService, ValidatorReturning(false), authenticated: false);

        await controller.Get("tautulli/home");

        await tokenService.DidNotReceive().GetServiceToken(Arg.Any<Identity>());
        Assert.That(controller.Response.StatusCode, Is.EqualTo(302));
        Assert.That(controller.Response.Headers.ContainsKey("Set-Cookie"), Is.False);
    }

    [Test]
    public async Task Get_BlockedByAccessControls_DoesNotMintServiceToken()
    {
        var tokenService = MatchingTokenService();
        var controller = CreateController(tokenService, ValidatorReturning(true), authenticated: true);

        await controller.Get("tautulli/home");

        await tokenService.DidNotReceive().GetServiceToken(Arg.Any<Identity>());
        Assert.That(controller.Response.Headers.ContainsKey("Set-Cookie"), Is.False);
    }

    [Test]
    public async Task Get_Allowed_MintsSecureHttpOnlyServiceCookieOverHttps()
    {
        var tokenService = MatchingTokenService();
        tokenService.ServiceName.Returns(new ServiceName("tautulli"));
        var validator = ValidatorReturning(false);
        var controller = CreateController(tokenService, validator, authenticated: true);

        await controller.Get("tautulli/home");

        var cookie = controller.Response.Headers["Set-Cookie"].ToString().ToLowerInvariant();
        Assert.That(cookie, Does.StartWith("svc=secret"));
        Assert.That(cookie, Does.Contain("secure"));
        Assert.That(cookie, Does.Contain("httponly"));
        validator.Received(1).ValidateAuthenticationStatus(
            Arg.Any<Identity>(),
            Arg.Is<ServiceName>(s => s.Value == "tautulli"),
            Arg.Any<ServiceUri>());
    }
}
