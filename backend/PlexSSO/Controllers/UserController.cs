using Microsoft.AspNetCore.Mvc;
using PlexSSO.Model;
using PlexSSO.Model.API;
using PlexSSO.Model.Types;
using PlexSSO.Service.Config;

namespace PlexSSO.Controllers
{
    /// <summary>Who is signed in, for the signed-in screen and to decide whether to offer the admin panel.</summary>
    [ApiController]
    [Route(Constants.ControllerPath)]
    public class UserController(IConfigurationService configurationService) : CommonAuthController
    {
        [HttpGet]
        public UserResponse Get()
        {
            if (!Identity.IsAuthenticated)
            {
                Response.StatusCode = 401;
                return new UserResponse { LoggedIn = false, Tier = AccessTier.NoAccess };
            }

            var thumbnail = Identity.Thumbnail?.Value;
            return new UserResponse
            {
                LoggedIn = true,
                UserIdentifier = Identity.UserIdentifier?.Value,
                Username = Identity.Username?.Value,
                DisplayName = Identity.DisplayName?.Value,
                Email = Identity.Email?.Value,
                Thumbnail = thumbnail != null && thumbnail.StartsWith("https://") && thumbnail != "https://about:blank"
                    ? thumbnail
                    : null,
                Tier = Identity.AccessTier,
                IsOwner = Identity.AccessTier == AccessTier.Owner,
                AdminPanelEnabled = configurationService.Config.AdminPanelEnabled
            };
        }
    }
}
