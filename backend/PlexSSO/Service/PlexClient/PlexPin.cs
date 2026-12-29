namespace PlexSSO.Service.PlexClient;

/// <summary>A sign-in at plex.tv that is in progress. Whoever holds it gets the user's token, so never expose it.</summary>
public record PlexPin(string Id, string Code);
