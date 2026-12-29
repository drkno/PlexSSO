using System.IO;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using PlexSSO.Service.Auth;
using PlexSSO.Service.Config;

namespace PlexSSO.Test.Service.Auth;

public static class SessionServiceFactory
{
    /// <summary>Without a directory, nothing is loaded or saved.</summary>
    public static SessionService Create(string directory = null, IDataProtectionProvider dataProtection = null)
    {
        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.GetConfigurationDirectory()
            .Returns(directory ?? Path.Combine(Path.GetTempPath(), "plexsso-test-does-not-exist"));
        return new SessionService(configurationService, dataProtection ?? new EphemeralDataProtectionProvider(),
            NullLogger<SessionService>.Instance);
    }
}
