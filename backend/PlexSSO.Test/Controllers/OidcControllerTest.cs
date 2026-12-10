using System.Collections.Generic;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NUnit.Framework;
using System;
using System.Text;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Service.Auth;
using PlexSSO.Oidc.Plugin.Controllers;
using PlexSSO.Oidc.Plugin.Model;
using PlexSSO.Oidc.Plugin.Service;
using PlexSSO.Service.Config;

namespace PlexSSO.Test.Controllers;

public class OidcControllerTest
{
    private IOidcService _oidcService;
    private IConfigurationService _configurationService;
    private OidcConfig _oidcConfig;
    private IAuthValidator _authValidator;

    [SetUp]
    public void Setup()
    {
        _oidcService = Substitute.For<IOidcService>();

        _oidcConfig = new OidcConfig { Enabled = true };
        _configurationService = Substitute.For<IConfigurationService>();
        _configurationService.GetPluginConfig<OidcConfig>(OidcConstants.PluginName).Returns(_oidcConfig);

        _authValidator = Substitute.For<IAuthValidator>();
        SetAccessBlocked(false);
        _oidcService.GetServiceName(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
    }

    private void SetAccessBlocked(bool blocked)
    {
        _authValidator.ValidateAuthenticationStatus(Arg.Any<Identity>(), Arg.Any<ServiceName>(), Arg.Any<ServiceUri>())
            .Returns(new SsoResponse(true, true, blocked, AccessTier.NormalUser, blocked ? 403 : 200, ""));
    }

    private void AllowClient(string clientId, string redirectUri, string code = "abc123")
    {
        _oidcService.IsRedirectUriAllowed(clientId, redirectUri).Returns(true);
        _oidcService.CreateAuthorizationCode(Arg.Any<Identity>(), clientId, redirectUri, Arg.Any<string>(), Arg.Any<string>())
            .Returns(code);
    }

    private OidcController CreateController(bool authenticated)
    {
        var controller = new OidcController(_oidcService, _configurationService, _authValidator);

        var httpContext = new DefaultHttpContext();
        var claims = new List<Claim>
        {
            new Claim(Constants.UsernameClaim, "victim"),
            new Claim(Constants.EmailClaim, "victim@example.invalid"),
        };
        if (authenticated)
        {
            claims.Add(new Claim(Constants.AccessTokenClaim, "plex-token"));
        }

        var identity = new ClaimsIdentity(claims, "TestAuthType");
        httpContext.User = new ClaimsPrincipal(identity);
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        return controller;
    }

    [Test]
    public void Authorize_NotAuthenticated_RedirectsToLogin_AndNeverCreatesACode()
    {
        var controller = CreateController(authenticated: false);

        var result = controller.Authorize("code", "jellyfin-evil", "https://attacker.example/cb", "state1", "nonce1");

        Assert.That(result, Is.InstanceOf<RedirectResult>());
        Assert.That(((RedirectResult)result).Url, Does.StartWith("/sso/login"));
        _oidcService.DidNotReceive().CreateAuthorizationCode(
            Arg.Any<PlexSSO.Model.Internal.Identity>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public void Authorize_UnsupportedResponseType_ReturnsBadRequest()
    {
        var controller = CreateController(authenticated: true);

        var result = controller.Authorize("token", "jellyfin", "https://jellyfin.example.com/cb", "state1", "nonce1");

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public void Authorize_PluginDisabled_ReturnsNotFound()
    {
        _oidcConfig.Enabled = false;
        var controller = CreateController(authenticated: true);

        var result = controller.Authorize("code", "jellyfin", "https://jellyfin.example.com/cb", "state1", "nonce1");

        Assert.That(result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public void Authorize_UnregisteredClientRejectedByService_ReturnsBadRequest_AndNeverRedirectsToAttackerUri()
    {
        // When the OIDC service rejects the client_id/redirect_uri pair (unregistered client), the controller must
        // return an error response directly and must NEVER issue a redirect to the caller-supplied redirect_uri - doing
        // so is exactly what let an attacker exfiltrate a victim's authorization code.

        var controller = CreateController(authenticated: true);

        var result = controller.Authorize(
            "code", "jellyfin-evil", "https://attacker.example/cb", "state1", "nonce1");

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(result, Is.Not.InstanceOf<RedirectResult>());
    }

    [Test]
    public void Authorize_RegisteredClientAllowedByService_RedirectsWithCodeAndState()
    {
        AllowClient("jellyfin", "https://jellyfin.example.com/cb");

        var controller = CreateController(authenticated: true);

        var result = controller.Authorize(
            "code", "jellyfin", "https://jellyfin.example.com/cb", "state1", "nonce1");

        Assert.That(result, Is.InstanceOf<RedirectResult>());
        var redirectUrl = ((RedirectResult)result).Url;
        Assert.That(redirectUrl, Does.StartWith("https://jellyfin.example.com/cb"));
        Assert.That(redirectUrl, Does.Contain("code=abc123"));
        Assert.That(redirectUrl, Does.Contain("state=state1"));
    }

    // --- /oidc/token ---------------------------------------------------------------------------

    [Test]
    public void Token_UnsupportedGrantType_ReturnsBadRequest()
    {
        var controller = CreateController(authenticated: false);

        var result = controller.Token("client_credentials", "code123", "https://jellyfin.example.com/cb", "jellyfin");

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public void Token_PluginDisabled_ReturnsNotFound()
    {
        _oidcConfig.Enabled = false;
        var controller = CreateController(authenticated: false);

        var result = controller.Token("authorization_code", "code123", "https://jellyfin.example.com/cb", "jellyfin");

        Assert.That(result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public void Token_ServiceRejectsExchange_ReturnsBadRequest()
    {
        _oidcService.ExchangeCodeForToken(Arg.Any<string>(), "bad-code", "jellyfin", "https://jellyfin.example.com/cb", Arg.Any<string>(), Arg.Any<string>())
            .Returns((OidcTokenResponse)null);
        var controller = CreateController(authenticated: false);

        var result = controller.Token("authorization_code", "bad-code", "https://jellyfin.example.com/cb", "jellyfin");

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public void Token_ServiceReturnsToken_ReturnsOkWithToken()
    {
        var tokenResponse = new OidcTokenResponse
        {
            AccessToken = "the-jwt",
            IdToken = "the-jwt",
            ExpiresIn = 3600,
            TokenType = "Bearer"
        };
        _oidcService.ExchangeCodeForToken(Arg.Any<string>(), "good-code", "jellyfin", "https://jellyfin.example.com/cb", Arg.Any<string>(), Arg.Any<string>())
            .Returns(tokenResponse);
        var controller = CreateController(authenticated: false);

        var result = controller.Token("authorization_code", "good-code", "https://jellyfin.example.com/cb", "jellyfin");

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
        Assert.That(((OkObjectResult)result).Value, Is.SameAs(tokenResponse));
    }

    [Test]
    public void Authorize_UserBlockedByAccessControls_RedirectsWithAccessDenied_AndNeverCreatesACode()
    {
        AllowClient("jellyfin", "https://jellyfin.example.com/cb");
        SetAccessBlocked(true);
        var controller = CreateController(authenticated: true);

        var result = controller.Authorize("code", "jellyfin", "https://jellyfin.example.com/cb", "state1", "nonce1");

        var url = ((RedirectResult)result).Url;
        Assert.That(url, Does.Contain("error=access_denied"));
        Assert.That(url, Does.Not.Contain("code="));
        _oidcService.DidNotReceive().CreateAuthorizationCode(
            Arg.Any<Identity>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public void Authorize_ChecksAccessAgainstClientServiceName()
    {
        AllowClient("jellyfin", "https://jellyfin.example.com/cb");
        _oidcService.GetServiceName("jellyfin").Returns("media");
        var controller = CreateController(authenticated: true);

        controller.Authorize("code", "jellyfin", "https://jellyfin.example.com/cb", "state1", "nonce1");

        _authValidator.Received().ValidateAuthenticationStatus(
            Arg.Any<Identity>(), Arg.Is<ServiceName>(s => s.Value == "media"), Arg.Any<ServiceUri>());
    }

    [Test]
    public void Authorize_StateIsEscaped_SoItCannotInjectParameters()
    {
        AllowClient("jellyfin", "https://jellyfin.example.com/cb");
        var controller = CreateController(authenticated: true);

        var result = controller.Authorize("code", "jellyfin", "https://jellyfin.example.com/cb", "s&code=evil", "nonce1");

        var url = ((RedirectResult)result).Url;
        Assert.That(url, Does.Contain("state=s%26code%3Devil"));
        Assert.That(url, Does.Not.Contain("code=evil"));
    }

    [Test]
    public void Authorize_PlainPkceMethod_IsRejected()
    {
        AllowClient("jellyfin", "https://jellyfin.example.com/cb");
        var controller = CreateController(authenticated: true);

        var result = controller.Authorize("code", "jellyfin", "https://jellyfin.example.com/cb", "s", "n", "challenge", "plain");

        Assert.That(((RedirectResult)result).Url, Does.Contain("error=invalid_request"));
    }

    [Test]
    public void Authorize_RequirePkceWithoutChallenge_IsRejected()
    {
        _oidcConfig.RequirePkce = true;
        AllowClient("jellyfin", "https://jellyfin.example.com/cb");
        var controller = CreateController(authenticated: true);

        var result = controller.Authorize("code", "jellyfin", "https://jellyfin.example.com/cb", "s", "n");

        Assert.That(((RedirectResult)result).Url, Does.Contain("error=invalid_request"));
    }

    [Test]
    public void Token_BasicAuthCredentials_ArePassedToService()
    {
        var controller = CreateController(authenticated: false);
        controller.Request.Headers.Authorization =
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("jellyfin:s%3Acret"));

        controller.Token("authorization_code", "code1", "https://jellyfin.example.com/cb", null);

        _oidcService.Received().ExchangeCodeForToken(
            Arg.Any<string>(), "code1", "jellyfin", "https://jellyfin.example.com/cb", "s:cret", Arg.Any<string>());
    }
}
