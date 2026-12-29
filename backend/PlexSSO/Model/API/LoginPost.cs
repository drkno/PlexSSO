namespace PlexSSO.Model.API
{
    public class LoginPost
    {
        /// <summary>Stay signed in for longer.</summary>
        public bool Remember { get; set; }
    }

    public class LoginStartResponse
    {
        /// <summary>Where the user signs in to Plex.</summary>
        public string AuthUrl { get; init; }
    }
}
