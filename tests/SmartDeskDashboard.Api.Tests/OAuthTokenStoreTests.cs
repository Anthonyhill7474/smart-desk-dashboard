using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public sealed class OAuthTokenStoreTests
{
    private const string Provider = "spotify";
    private const string Client = "synthetic-client";
    private const string RefreshToken = "synthetic-refresh";

    [Fact]
    public void KeychainAccountsAreStableAndIsolatedByProviderAndClient()
    {
        Assert.True(MacKeychainOAuthTokenStore.TryAccount(Provider, Client, out var account));
        Assert.True(MacKeychainOAuthTokenStore.TryAccount(Provider, Client, out var repeat));
        Assert.True(MacKeychainOAuthTokenStore.TryAccount("google-calendar", Client, out var otherProvider));
        Assert.True(MacKeychainOAuthTokenStore.TryAccount(Provider, "other-client", out var otherClient));

        var accountName = Encoding.UTF8.GetString(account);
        Assert.Matches("^spotify:[a-f0-9]{64}$", accountName);
        Assert.Equal(account, repeat);
        Assert.NotEqual(accountName, Encoding.UTF8.GetString(otherProvider));
        Assert.NotEqual(accountName, Encoding.UTF8.GetString(otherClient));
    }

    [Theory]
    [InlineData("spotify\n", Client)]
    [InlineData("spotify:calendar", Client)]
    [InlineData("Spotify", Client)]
    [InlineData(Provider, " ")]
    public void InvalidKeychainNamespaceIsRejected(string provider, string client)
    {
        Assert.False(MacKeychainOAuthTokenStore.TryAccount(provider, client, out var account));
        Assert.Empty(account);
    }

    [Fact]
    public void KeychainFormatWritesOnlyVersionAndRefreshTokenAndReadsVersionOne()
    {
        var bytes = MacKeychainOAuthTokenStore.EncodeCredential(RefreshToken);
        using var payload = JsonDocument.Parse(bytes);
        Assert.Equal(2, payload.RootElement.EnumerateObject().Count());
        Assert.Equal(1, payload.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(RefreshToken, payload.RootElement.GetProperty("RefreshToken").GetString());

        var credential = MacKeychainOAuthTokenStore.DecodeCredential(
            """{"Version":1,"RefreshToken":"synthetic-refresh"}"""u8);
        Assert.Equal(new OAuthStoredCredential(OAuthStoreStatus.Found, RefreshToken), credential);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not JSON")]
    [InlineData("null")]
    [InlineData("""{"RefreshToken":"synthetic-refresh"}""")]
    [InlineData("""{"Version":2,"RefreshToken":"synthetic-refresh"}""")]
    [InlineData("""{"Version":1}""")]
    [InlineData("""{"Version":1,"RefreshToken":" "}""")]
    public void InvalidKeychainRecordIsCorruptAndYieldsNoToken(string payload)
    {
        var credential = MacKeychainOAuthTokenStore.DecodeCredential(Encoding.UTF8.GetBytes(payload));
        Assert.Equal(new OAuthStoredCredential(OAuthStoreStatus.Corrupt), credential);
    }

    [Fact]
    public async Task KeychainConfigurationSelectsPlatformStoreWithoutOpeningItOnMac()
    {
        await using var app = BuildApplication("Keychain");
        var store = app.Services.GetRequiredService<IOAuthTokenStore>();
        if (OperatingSystem.IsMacOS())
        {
            Assert.IsType<MacKeychainOAuthTokenStore>(store);
            return;
        }

        Assert.IsType<UnavailableOAuthTokenStore>(store);
        await AssertUnavailable(store);
    }

    [Fact]
    public async Task UnknownStorageConfigurationDoesNotFallBackToMemory()
    {
        await using var app = BuildApplication("synthetic-unsupported-store");
        var store = Assert.IsType<UnavailableOAuthTokenStore>(app.Services.GetRequiredService<IOAuthTokenStore>());
        await AssertUnavailable(store);
    }

    private static WebApplication BuildApplication(string storage) =>
        Program.BuildApplication([
            "--environment", "Production",
            "--Integrations:Spotify:Provider", "Spotify",
            "--Integrations:OAuth:Storage", storage,
            "--Playback:Provider", "Mock"
        ]);

    private static async Task AssertUnavailable(IOAuthTokenStore store)
    {
        Assert.False(await store.WriteAsync(Provider, Client, RefreshToken, default));
        Assert.Equal(new OAuthStoredCredential(OAuthStoreStatus.Unavailable),
            await store.ReadAsync(Provider, Client, default));
        Assert.False(await store.DeleteAsync(Provider, Client, default));
    }
}
