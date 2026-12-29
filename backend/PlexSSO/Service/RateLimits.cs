using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace PlexSSO.Service;

/// <summary>Per-address limits for endpoints that anyone can call and that are costly or worth guessing at.</summary>
public static class RateLimits
{
    public const string LoginStart = "login-start";
    public const string LoginComplete = "login-complete";

    public static void Register(IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            Add(options, LoginStart, 30);
            // The login page asks about once a second while the user is at plex.tv
            Add(options, LoginComplete, 300);
        });
    }

    /// <summary>Lets plugins register their own per-client rate-limit policies without modifying core.</summary>
    public static void AddPolicy(IServiceCollection services, string policy, int perMinute)
    {
        services.Configure<RateLimiterOptions>(options => Add(options, policy, perMinute));
    }

    private static void Add(RateLimiterOptions options, string policy, int perMinute)
    {
        options.AddPolicy(policy, context => GetClient(context) is { } client
            ? RateLimitPartition.GetFixedWindowLimiter(client, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = perMinute,
                Window = TimeSpan.FromMinutes(1)
            })
            : RateLimitPartition.GetNoLimiter(string.Empty));
    }

    /// <summary>
    /// The address to limit by, or null if it isn't known. A proxy that doesn't forward the address looks like a private
    /// one that sends everyone's requests: limiting that would let anybody lock everybody else out.
    /// </summary>
    public static string GetClient(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        // From a public address it's most likely not our proxy, and could claim to be a different client every time
        if (address == null || IsPrivate(address))
        {
            // The last entry is the one our own proxy added; the browser can make up those before it
            var forwarded = context.Request.Headers["X-Forwarded-For"].ToString().Split(',').Last().Trim();
            if (!IPAddress.TryParse(forwarded, out address))
            {
                return null;
            }
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        // One IPv6 user usually has a whole /64 to pick addresses from
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes(), 0, 8)
            : address.ToString();
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (IPAddress.IsLoopback(address) || address.IsIPv6UniqueLocal || address.IsIPv6LinkLocal)
        {
            return true;
        }
        var bytes = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork
               && (bytes[0] == 10
                   || bytes[0] == 172 && bytes[1] is >= 16 and < 32
                   || bytes[0] == 192 && bytes[1] == 168
                   // Carrier-grade NAT, which VPNs such as Tailscale also use
                   || bytes[0] == 100 && bytes[1] is >= 64 and < 128);
    }
}
