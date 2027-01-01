using System;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;

namespace PlexSSO.Extensions;

public static class HttpClientExtensions
{
    /// <summary>
    /// Registers a client for calling another service with a user's credentials. It doesn't follow redirects, which could
    /// send those somewhere else, or keep cookies, which would be shared between users.
    /// </summary>
    public static IHttpClientBuilder AddServiceHttpClient(this IServiceCollection services, string name)
    {
        return services.AddHttpClient(name, client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                // Singletons hold on to these clients, so without this a busy connection would never notice DNS changes
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            });
    }
}
