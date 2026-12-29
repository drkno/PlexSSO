using System.Collections.Generic;
using NUnit.Framework;
using PlexSSO.Model.Internal;
using PlexSSO.Model.Types;

namespace PlexSSO.Test.Service.Config;

public class PlexSsoConfigTest
{
    [Test]
    public void ToString_DoesNotIdentifyAnyone()
    {
        var config = new PlexSsoConfig
        {
            ServerIdentifier = new ServerIdentifier("private-server"),
            OwnerIdentifier = "private-owner",
            OwnerAccountId = 987654321,
            TwoFactorExempt = [new Username("private-user")],
            AccessControls = new Dictionary<string, PlexSsoConfig.AccessControl[]>
            {
                ["sonarr"] = [new PlexSsoConfig.AccessControl { Exempt = [new Username("private-friend")] }]
            }
        };

        Assert.That(config.ToString(), Does.Contain("sonarr").And.Not.Contain("private-").And.Not.Contain("987654321"));
    }
}
