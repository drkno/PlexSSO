using Microsoft.AspNetCore.Mvc;
using PlexSSO.Model;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;
using PlexSSO.Service;

namespace PlexSSO.Controllers
{
    public abstract class CommonAuthController : ControllerBase
    {
        private Identity _identity;

        protected Identity Identity => _identity ??= new Identity(User.Claims);

        protected Protocol Protocol => ForwardedProtocol.IsHttps(Request) ? Protocol.Https : Protocol.Http;

        protected ServiceName ServiceName
        {
            get
            {
                var serviceName = GetHeader(Constants.SsoServiceHeader, null);
                return string.IsNullOrWhiteSpace(serviceName) ? null : new ServiceName(serviceName);
            }
        }

        protected ServiceUri ServiceUri
        {
            get
            {
                var serviceUri = GetHeader(Constants.SsoOrigionalUriHeader, null);
                return string.IsNullOrWhiteSpace(serviceUri) ? null : new ServiceUri(serviceUri);
            }
        }

        private string GetHeader(string key, string defaultValue)
        {
            if (!HttpContext.Request.Headers.TryGetValue(key, out var headerValue))
            {
                headerValue = defaultValue;
            }
            return headerValue;
        }
    }
}
