using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Service.Auth;

namespace PlexSSO.Controllers
{
    [ApiController]
    [Route(Constants.ControllerPath)]
    public class LogoutController : CommonAuthController
    {
        private readonly IEnumerable<ISignOutHandler> _signOutHandlers;
        private readonly ILogger<LogoutController> _logger;

        public LogoutController(IEnumerable<ISignOutHandler> signOutHandlers, ILogger<LogoutController> logger)
        {
            _signOutHandlers = signOutHandlers;
            _logger = logger;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<BasicResponse> Logout()
        {
            try
            {
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                if (Identity.IsAuthenticated)
                {
                    foreach (var handler in _signOutHandlers)
                    {
                        handler.OnSignedOut(Identity);
                    }
                }
                return new BasicResponse(true);
            }
            catch (Exception e)
            {
                _logger.LogError("Failed to log a user out: {e}", e);
                Response.StatusCode = 400;
                return new BasicResponse(false);
            }
        }
    }
}

