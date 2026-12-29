using System.Net;

namespace SmartDeskDashboard.Api;

internal enum SpotifyConnectionState { Disconnected, Configured, Loading, Available, Stale, Error }

internal interface ISpotifyStatusSource
{
    // Read the current local snapshot. Provider I/O belongs in the integration itself.
    SpotifyConnectionState GetState();
}

internal sealed record IntegrationStatusSnapshot(
    string Spotify, string SpotifyAuthorization, bool SpotifyPlaybackSelected, bool SpotifyLoopbackAvailable);

internal sealed class SpotifyIntegrationStatus(
    IConfiguration configuration, ILogger<SpotifyIntegrationStatus> logger, ISpotifyStatusSource? source = null,
    SpotifyAuthorization? authorization = null)
{
    private readonly bool enabled = SpotifyAuthorizationEndpoints.IsSelected(configuration) ||
        (bool.TryParse(configuration["Spotify:Enabled"], out var value) && value);

    public IntegrationStatusSnapshot GetSnapshot(HttpContext context)
    {
        var configured = authorization?.IsConfigured == true;
        var mode = configured ? "configured"
            : SpotifyAuthorizationEndpoints.IsSelected(configuration) ? "not-configured" : "disabled";
        var playbackSelected = string.Equals(configuration["Playback:Provider"], "Spotify", StringComparison.OrdinalIgnoreCase);
        var loopbackAvailable = configured && context.Request.Scheme == "http" && context.Connection.LocalPort == 5080
            && context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote);
        return new(ReadState(), mode, playbackSelected, loopbackAvailable);
    }

    private string ReadState()
    {
        if (!enabled)
            return "disconnected";

        try
        {
            return (source?.GetState() ?? SpotifyConnectionState.Configured) switch
            {
                SpotifyConnectionState.Disconnected => "disconnected",
                SpotifyConnectionState.Configured => "configured",
                SpotifyConnectionState.Loading => "loading",
                SpotifyConnectionState.Available => "available",
                SpotifyConnectionState.Stale => "stale",
                _ => "error"
            };
        }
        catch (Exception)
        {
            // Provider exceptions can contain private request and response details.
            logger.LogWarning("Spotify integration status could not be read.");
            return "error";
        }
    }
}
