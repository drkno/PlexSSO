using System.Threading.Tasks;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;

namespace PlexSSO.Service
{
    public interface ITokenService
    {
        /// <summary>
        /// The name access rules for this service are expected to use. It is checked in addition to the requested
        /// subdomain, as the two can differ (e.g. "tautulli" hosted at plexpy.example.com). Null to only check the subdomain.
        /// </summary>
        ServiceName ServiceName => null;

        bool Matches((Protocol, string, string) redirectComponents);
        Task<AuthenticationToken> GetServiceToken(Identity identity);
    }
}
