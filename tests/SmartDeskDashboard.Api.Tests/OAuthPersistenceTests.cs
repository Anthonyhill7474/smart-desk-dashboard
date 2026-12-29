using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public sealed class OAuthPersistenceTests
{
    private const string Client = "synthetic-client";
    private const string Refresh = "synthetic-refresh";
    private const string Rotated = "synthetic-rotated";

    [Fact]
    public async Task PersistsAndRestoresAcrossServicesWithRotationAndMissingReplacement()
    {
        var store = new MemoryOAuthTokenStore();
        using var provider = new Provider();
        using var first = Create(store, provider);
        provider.Reply("access-1", Refresh);
        await Authorize(first);
        Assert.Equal(Refresh, (await store.ReadAsync("spotify", Client, default)).RefreshToken);

        using var second = Create(store, provider);
        await second.RestoreAsync(default);
        Assert.Equal(SpotifyConnectionState.Stale, second.GetState());
        provider.Reply("access-2", Rotated);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => second.GetAccessTokenAsync(default)));
        Assert.All(results, result => Assert.Equal("access-2", result));
        Assert.Equal(2, provider.RequestCount);
        Assert.Equal(Rotated, (await store.ReadAsync("spotify", Client, default)).RefreshToken);

        using var third = Create(store, provider);
        provider.Reply("access-3", null);
        Assert.Equal("access-3", await third.GetAccessTokenAsync(default));
        Assert.Equal(Rotated, (await store.ReadAsync("spotify", Client, default)).RefreshToken);
        Assert.True(await third.DisconnectAsync(default));
        using var fourth = Create(store, provider);
        Assert.Null(await fourth.GetAccessTokenAsync(default));
        Assert.Equal(SpotifyConnectionState.Disconnected, fourth.GetState());
    }

    [Fact]
    public async Task TemporaryFailureKeepsCredentialAndInvalidGrantRemovesIt()
    {
        var store = new MemoryOAuthTokenStore();
        await store.WriteAsync("spotify", Client, Refresh, default);
        using var provider = new Provider();
        using var authorization = Create(store, provider);
        provider.Reply(HttpStatusCode.ServiceUnavailable, new { error = "temporary" });
        Assert.Null(await authorization.GetAccessTokenAsync(default));
        Assert.Equal(Refresh, (await store.ReadAsync("spotify", Client, default)).RefreshToken);
        provider.Reply(HttpStatusCode.BadRequest, new { error = "invalid_grant" });
        Assert.Null(await authorization.GetAccessTokenAsync(default));
        Assert.Equal(OAuthStoreStatus.Missing, (await store.ReadAsync("spotify", Client, default)).Status);
        Assert.Equal(SpotifyConnectionState.Disconnected, authorization.GetState());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoreReadFailuresAreExplicitAndNeverRequestTokens(bool corrupt)
    {
        var store = new FaultStore { Status = corrupt ? OAuthStoreStatus.Corrupt : OAuthStoreStatus.Unavailable };
        using var provider = new Provider();
        using var authorization = Create(store, provider);
        Assert.Null(await authorization.GetAccessTokenAsync(default));
        Assert.Equal(SpotifyConnectionState.Error, authorization.GetState());
        Assert.Equal(0, provider.RequestCount);
    }

    [Fact]
    public async Task InitialPersistenceFailureIsNotReportedAsAuthorization()
    {
        var store = new FaultStore { FailWrites = true };
        using var provider = new Provider();
        using var authorization = Create(store, provider);
        provider.Reply("access", Refresh);
        var (location, nonce) = await authorization.BeginAsync(default);
        var state = QueryHelpers.ParseQuery(new Uri(location).Query)["state"].ToString();
        Assert.False(await authorization.CompleteAsync(state, nonce, "synthetic-code", default));
        Assert.Equal(SpotifyConnectionState.Error, authorization.GetState());
        Assert.Equal(OAuthStoreStatus.Missing, (await store.Inner.ReadAsync("spotify", Client, default)).Status);
    }

    [Fact]
    public async Task FailedRemovalIsReportedAndClearsInMemorySession()
    {
        var store = new FaultStore { FailDeletes = true };
        await store.Inner.WriteAsync("spotify", Client, Refresh, default);
        using var provider = new Provider();
        using var authorization = Create(store, provider);
        await authorization.RestoreAsync(default);
        Assert.False(await authorization.DisconnectAsync(default));
        Assert.Equal(SpotifyConnectionState.Error, authorization.GetState());
        Assert.Null(await authorization.GetAccessTokenAsync(default));
        Assert.Equal(0, provider.RequestCount);
    }

    [Fact]
    public async Task RotationPersistenceFailureRemainsErrorUntilStored()
    {
        var store = new FaultStore();
        await store.Inner.WriteAsync("spotify", Client, Refresh, default);
        using var provider = new Provider();
        using var authorization = Create(store, provider);
        store.FailWrites = true;
        provider.Reply("access-2", Rotated);
        Assert.Null(await authorization.GetAccessTokenAsync(default));
        Assert.Equal(SpotifyConnectionState.Error, authorization.GetState());
        Assert.Equal(Refresh, (await store.Inner.ReadAsync("spotify", Client, default)).RefreshToken);
        store.FailWrites = false;
        provider.Reply("access-3", null);
        Assert.Equal("access-3", await authorization.GetAccessTokenAsync(default));
        Assert.Equal(Rotated, (await store.Inner.ReadAsync("spotify", Client, default)).RefreshToken);
    }

    [Fact]
    public async Task DisconnectDuringRefreshDoesNotRestoreSessionOrCredential()
    {
        var store = new MemoryOAuthTokenStore();
        await store.WriteAsync("spotify", Client, Refresh, default);
        using var provider = new Provider { Block = true };
        using var authorization = Create(store, provider);
        provider.Reply("access", Rotated);
        var refresh = authorization.GetAccessTokenAsync(default);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disconnect = authorization.DisconnectAsync(default);
        provider.Release.TrySetResult();
        Assert.Null(await refresh);
        Assert.True(await disconnect);
        Assert.Equal(OAuthStoreStatus.Missing, (await store.ReadAsync("spotify", Client, default)).Status);
        Assert.Equal(SpotifyConnectionState.Disconnected, authorization.GetState());
    }

    [Fact]
    public async Task DisconnectDuringAuthorizationDoesNotRestoreSessionOrCredential()
    {
        var store = new MemoryOAuthTokenStore();
        using var provider = new Provider { Block = true };
        using var authorization = Create(store, provider);
        var (location, nonce) = await authorization.BeginAsync(default);
        var state = QueryHelpers.ParseQuery(new Uri(location).Query)["state"].ToString();
        provider.Reply("access", Refresh);
        var complete = authorization.CompleteAsync(state, nonce, "synthetic-code", default);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disconnect = authorization.DisconnectAsync(default);
        provider.Release.TrySetResult();
        Assert.False(await complete);
        Assert.True(await disconnect);
        Assert.Equal(OAuthStoreStatus.Missing, (await store.ReadAsync("spotify", Client, default)).Status);
        Assert.Equal(SpotifyConnectionState.Disconnected, authorization.GetState());
    }

    [Fact]
    public async Task CredentialsAreSeparatedByProviderAndClient()
    {
        var store = new MemoryOAuthTokenStore();
        await store.WriteAsync("spotify", Client, Refresh, default);
        await store.WriteAsync("google", Client, "synthetic-google", default);
        Assert.Equal(OAuthStoreStatus.Missing, (await store.ReadAsync("spotify", "different-client", default)).Status);
        Assert.True(await store.DeleteAsync("spotify", Client, default));
        Assert.Equal("synthetic-google", (await store.ReadAsync("google", Client, default)).RefreshToken);
    }

    private static SpotifyAuthorization Create(IOAuthTokenStore store, Provider provider)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Integrations:Spotify:ClientId"] = Client,
            ["Integrations:Spotify:RedirectUri"] = SpotifyAuthorization.RedirectUri
        }).Build();
        return new SpotifyAuthorization(configuration, new SpotifyTokenClient(new HttpClient(provider, false)),
            TimeProvider.System, store);
    }

    private static async Task Authorize(SpotifyAuthorization authorization)
    {
        var (location, nonce) = await authorization.BeginAsync(default);
        var state = QueryHelpers.ParseQuery(new Uri(location).Query)["state"].ToString();
        Assert.True(await authorization.CompleteAsync(state, nonce, "synthetic-code", default));
    }

    private sealed class Provider : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, object Body)> replies = new();
        public int RequestCount { get; private set; }
        public bool Block { get; init; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Reply(string access, string? refresh) =>
            Reply(HttpStatusCode.OK, new { access_token = access, refresh_token = refresh, expires_in = 60, token_type = "Bearer" });
        public void Reply(HttpStatusCode status, object body) => replies.Enqueue((status, body));
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            RequestCount++;
            if (Block)
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(token);
            }
            var (status, body) = replies.Dequeue();
            return new HttpResponseMessage(status) { Content = JsonContent.Create(body) };
        }
    }

    private sealed class FaultStore : IOAuthTokenStore
    {
        public MemoryOAuthTokenStore Inner { get; } = new();
        public OAuthStoreStatus Status { get; init; } = OAuthStoreStatus.Found;
        public bool FailWrites { get; set; }
        public bool FailDeletes { get; set; }
        public Task<OAuthStoredCredential> ReadAsync(string provider, string clientId, CancellationToken cancellationToken) =>
            Status == OAuthStoreStatus.Found
                ? Inner.ReadAsync(provider, clientId, cancellationToken)
                : Task.FromResult(new OAuthStoredCredential(Status));
        public Task<bool> WriteAsync(string provider, string clientId, string refreshToken, CancellationToken cancellationToken) =>
            FailWrites ? Task.FromResult(false) : Inner.WriteAsync(provider, clientId, refreshToken, cancellationToken);
        public Task<bool> DeleteAsync(string provider, string clientId, CancellationToken cancellationToken) =>
            FailDeletes ? Task.FromResult(false) : Inner.DeleteAsync(provider, clientId, cancellationToken);
    }
}
