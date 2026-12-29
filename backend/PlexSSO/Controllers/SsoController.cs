using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Service.Auth;

namespace PlexSSO.Controllers
{
    [ApiController]
    [Route(Constants.ControllerPath)]
    public class SsoController : CommonAuthController
    {
        private readonly ILogger<SsoController> _logger;
        private readonly IAuthValidator _authValidator;

        public SsoController(
            ILogger<SsoController> logger,
            IAuthValidator authValidator)
        {
            _logger = logger;
            _authValidator = authValidator;
        }

        [HttpGet]
        public SsoResponse Get()
        {
            var response = _authValidator.ValidateAuthenticationStatus(Identity, ServiceName, ServiceUri);
            Response.StatusCode = response.Status;

            if (Identity.IsAuthenticated)
            {
                var successUser = Response.Headers.TryAdd(Constants.SsoResponseUserHeader, ToHeader(Identity.Username.Value));
                var successEmail = Response.Headers.TryAdd(Constants.SsoResponseEmailHeader, ToHeader(Identity.Email.Value));

                if (!successUser || !successEmail)
                {
                    _logger.LogWarning("Adding response headers failed:\n{headers}", Response.Headers);
                }
            }
            return response;
        }

        // Other than these, any character is allowed: see ResponseHeaderEncodingSelector in ProgramHost
        private static string ToHeader(string value) => string.Concat(value.Where(c => !char.IsControl(c)));
    }
}
