namespace PlexSSO.Model
{
    public static class Constants
    {
        public const string ConfigurationDirectoryKey = "config";
        public const string ConfigurationFileName = "config.json";

        public const string ApplicationName = "PlexSSO";
        public const int PortNumber = 4200;
        public const string ApiPrefix = "api/v2/";
        public const string ControllerPath = ApiPrefix + "[controller]";
        public const string HealthcheckPath = "/" + ApiPrefix + "healthcheck";
        public const string FourOhThreePath = "/sso/403";

        public const string CookieName = "kPlexSSOKookieV2";
        /// <summary>Only sent to this host, unlike <see cref="CookieName"/>. See SessionService.</summary>
        public const string HostCookieName = "kPlexSSOHostKookie";
        public const string LoginCookieName = "kPlexSSOLoginKookie";
        public const int LoginExpireMinutes = 15;

        /// <summary>How long a sign-in lasts without use, and in total. The longer ones are for "remember me".</summary>
        public const int CookieExpireDays = 1;
        public const int SessionMaxDays = 7;
        public const int RememberedCookieExpireDays = 30;
        public const int RememberedSessionMaxDays = 90;
        public const int RedirectCookieExpireDays = 1;
        public const int KeyLifeSpanDays = 500;
        public const int AccessTierRevalidationMinutes = 60;
        public const int AccessTierFailureRetryMinutes = 1;

        public const string CsrfCookieName = "kPlexSSOCsrfKookie";
        public const string CsrfHeaderName = "X-PlexSSO-CSRF-Token";

        public const string PoweredByHeaderName = "X-Powered-By";
        public const string PoweredByHeaderValue = "One small piece of fairy cake";

        public const string AccessTierClaim = "AccessTier";
        public const string AccessTokenClaim = "AccessToken";
        public const string ServerIdentifierClaim = "ServerIdentifier";
        public const string UsernameClaim = "Username";
        public const string DisplayNameClaim = "DisplayName";
        public const string EmailClaim = "Email";
        public const string ThumbnailClaim = "Thumbnail";
        public const string SessionIdClaim = "SessionId";
        public const string SessionExpiresAtClaim = "SessionExpiresAt";
        public const string SsoServiceHeader = "X-PlexSSO-For";
        public const string SsoOrigionalUriHeader = "X-PlexSSO-Original-URI";
        public const string UpstreamProtocolHeader = "X-Upstream-Protocol";
        public const string ForwardedProtoHeader = "X-Forwarded-Proto";
        public const string FrontEndHttpsHeader = "Front-End-Https";
        public const string ForwardedProtocolHeader = "X-Forwarded-Protocol";
        public const string ForwardedSslHeader = "X-Forwarded-Ssl";
        public const string UrlSchemeHeader = "X-Url-Scheme";

        public const string SsoResponseUserHeader = "X-PlexSSO-Username";
        public const string SsoResponseEmailHeader = "X-PlexSSO-Email";

        public const string DefaultAccessDeniedMessage = "Access Denied";
        public const string DefaultLoginRequiredMessage = "Login Required";
        public const string DefaultAuthorizedMessage = "Authorized";
    }
}
