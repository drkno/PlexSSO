using System;
using System.Collections.Generic;
using System.Security.Claims;
using PlexSSO.Model.Types;

namespace PlexSSO.Model.Internal
{
    public class Identity
    {
        public UserIdentifier UserIdentifier { get; set; }
        public AccessTier AccessTier { get; set; } = AccessTier.NoAccess;
        public AccessToken AccessToken { get; set; }
        public ServerIdentifier ServerIdentifier { get; set; }
        public Username Username { get; set; }
        public DisplayName DisplayName { get; set; }
        public Email Email { get; set; }
        public Thumbnail Thumbnail { get; set; } = new Thumbnail("https://about:blank");
        public bool IsAuthenticated { get; set; }

        /// <summary>Identifies this sign-in, so it can be signed out. See SessionService.</summary>
        public string SessionId { get; set; }
        public DateTimeOffset? SessionExpiresAt { get; set; }

        /// <summary>
        /// Whether Plex currently reports <see cref="Email"/> as confirmed. Looked up when needed and deliberately not
        /// part of <see cref="AsClaims"/>, so a stale answer is never read back from the cookie.
        /// </summary>
        public bool EmailVerified { get; set; }

        public Identity(in IEnumerable<Claim> claims)
        {
            foreach (var claim in claims)
            {
                switch (claim.Type)
                {
                    case ClaimTypes.NameIdentifier:
                        UserIdentifier = new UserIdentifier(claim.Value);
                        break;
                    case Constants.AccessTierClaim:
                        AccessTier = (AccessTier)Enum.Parse(typeof(AccessTier), claim.Value);
                        break;
                    case Constants.AccessTokenClaim:
                        AccessToken = new AccessToken(claim.Value);
                        IsAuthenticated = true;
                        break;
                    case Constants.ServerIdentifierClaim:
                        ServerIdentifier = new ServerIdentifier(claim.Value);
                        break;
                    case Constants.UsernameClaim:
                        Username = new Username(claim.Value);
                        break;
                    case Constants.DisplayNameClaim:
                    case ClaimTypes.Name:
                        DisplayName = new DisplayName(claim.Value);
                        break;
                    case Constants.EmailClaim:
                    case ClaimTypes.Email:
                        Email = new Email(claim.Value);
                        break;
                    case Constants.SessionIdClaim:
                        SessionId = claim.Value;
                        break;
                    case Constants.SessionExpiresAtClaim:
                        SessionExpiresAt = DateTimeOffset.FromUnixTimeSeconds(long.Parse(claim.Value));
                        break;
                    case Constants.ThumbnailClaim:
                        Thumbnail = new Thumbnail(claim.Value);
                        break;
                }
            }
        }

        public IEnumerable<Claim> AsClaims()
        {
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, UserIdentifier.Value),
                new Claim(Constants.AccessTierClaim, AccessTier.ToString()),
                new Claim(Constants.AccessTokenClaim, AccessToken.Value),
                new Claim(Constants.ServerIdentifierClaim, ServerIdentifier.Value),
                new Claim(Constants.UsernameClaim, Username.Value),
                new Claim(Constants.DisplayNameClaim, DisplayName.Value),
                new Claim(Constants.EmailClaim, Email.Value),
                new Claim(Constants.ThumbnailClaim, Thumbnail.Value)
            };
            if (SessionId != null && SessionExpiresAt != null)
            {
                claims.Add(new Claim(Constants.SessionIdClaim, SessionId));
                claims.Add(new Claim(Constants.SessionExpiresAtClaim, SessionExpiresAt.Value.ToUnixTimeSeconds().ToString()));
            }
            return claims;
        }
    }
}
