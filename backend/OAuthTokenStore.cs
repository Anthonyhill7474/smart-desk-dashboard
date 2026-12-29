using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmartDeskDashboard.Api;

internal enum OAuthStoreStatus { Found, Missing, Corrupt, Unavailable }

internal readonly record struct OAuthStoredCredential(OAuthStoreStatus Status, string? RefreshToken = null);

internal interface IOAuthTokenStore
{
    Task<OAuthStoredCredential> ReadAsync(string provider, string clientId, CancellationToken cancellationToken);
    Task<bool> WriteAsync(string provider, string clientId, string refreshToken, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(string provider, string clientId, CancellationToken cancellationToken);
}

internal sealed class MemoryOAuthTokenStore : IOAuthTokenStore
{
    private readonly Dictionary<(string Provider, string Client), string> values = new();
    private readonly object sync = new();

    public Task<OAuthStoredCredential> ReadAsync(string provider, string clientId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
            return Task.FromResult(values.TryGetValue((provider, clientId), out var value)
                ? new OAuthStoredCredential(OAuthStoreStatus.Found, value)
                : new OAuthStoredCredential(OAuthStoreStatus.Missing));
    }

    public Task<bool> WriteAsync(string provider, string clientId, string refreshToken, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
            values[(provider, clientId)] = refreshToken;
        return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(string provider, string clientId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
            values.Remove((provider, clientId));
        return Task.FromResult(true);
    }
}

internal sealed class UnavailableOAuthTokenStore : IOAuthTokenStore
{
    public Task<OAuthStoredCredential> ReadAsync(string provider, string clientId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new OAuthStoredCredential(OAuthStoreStatus.Unavailable));
    }

    public Task<bool> WriteAsync(string provider, string clientId, string refreshToken, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }

    public Task<bool> DeleteAsync(string provider, string clientId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }
}

internal sealed class MacKeychainOAuthTokenStore : IOAuthTokenStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int NotFound = -25300;
    private const int Duplicate = -25299;
    private const int MaxCredentialBytes = 65536;
    private static readonly byte[] Service = Encoding.UTF8.GetBytes("com.smart-desk-dashboard.oauth");
    private readonly object sync = new();

    public Task<OAuthStoredCredential> ReadAsync(string provider, string clientId, CancellationToken cancellationToken) =>
        Guard(() => ReadCore(provider, clientId, cancellationToken),
            Task.FromResult(new OAuthStoredCredential(OAuthStoreStatus.Unavailable)));

    public Task<bool> WriteAsync(string provider, string clientId, string refreshToken, CancellationToken cancellationToken) =>
        Guard(() => WriteCore(provider, clientId, refreshToken, cancellationToken), Task.FromResult(false));

    public Task<bool> DeleteAsync(string provider, string clientId, CancellationToken cancellationToken) =>
        Guard(() => DeleteCore(provider, clientId, cancellationToken), Task.FromResult(false));

    private static T Guard<T>(Func<T> operation, T unavailable)
    {
        try { return operation(); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException
                                      or BadImageFormatException or SEHException)
        {
            return unavailable;
        }
    }

    private Task<OAuthStoredCredential> ReadCore(string provider, string clientId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS() || !TryAccount(provider, clientId, out var account))
            return Task.FromResult(new OAuthStoredCredential(OAuthStoreStatus.Unavailable));
        lock (sync)
        {
            var status = Find(account, out var length, out var data, out var item);
            try
            {
                if (status == NotFound)
                    return Task.FromResult(new OAuthStoredCredential(OAuthStoreStatus.Missing));
                if (status != 0)
                    return Task.FromResult(new OAuthStoredCredential(OAuthStoreStatus.Unavailable));
                if (length == 0 || length > MaxCredentialBytes)
                    return Task.FromResult(new OAuthStoredCredential(OAuthStoreStatus.Corrupt));
                if (data == IntPtr.Zero)
                    return Task.FromResult(new OAuthStoredCredential(OAuthStoreStatus.Unavailable));
                var bytes = new byte[(int)length];
                try
                {
                    Marshal.Copy(data, bytes, 0, bytes.Length);
                    return Task.FromResult(DecodeCredential(bytes));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(bytes);
                }
            }
            finally
            {
                if (data != IntPtr.Zero) SecKeychainItemFreeContent(IntPtr.Zero, data);
                if (item != IntPtr.Zero) CFRelease(item);
            }
        }
    }

    private Task<bool> WriteCore(string provider, string clientId, string refreshToken, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS() || string.IsNullOrWhiteSpace(refreshToken) ||
            !TryAccount(provider, clientId, out var account))
            return Task.FromResult(false);
        var bytes = EncodeCredential(refreshToken);
        try
        {
            if (bytes.Length > MaxCredentialBytes) return Task.FromResult(false);
            lock (sync)
            {
                var status = Find(account, out _, out var data, out var item);
                try
                {
                    if (status == NotFound)
                    {
                        status = SecKeychainAddGenericPassword(IntPtr.Zero, (uint)Service.Length, Service,
                            (uint)account.Length, account, (uint)bytes.Length, bytes, out var added);
                        if (added != IntPtr.Zero) CFRelease(added);
                        if (status != Duplicate) return Task.FromResult(status == 0);
                        status = Find(account, out _, out data, out item);
                    }
                    return Task.FromResult(status == 0 && item != IntPtr.Zero &&
                        SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)bytes.Length, bytes) == 0);
                }
                finally
                {
                    if (data != IntPtr.Zero) SecKeychainItemFreeContent(IntPtr.Zero, data);
                    if (item != IntPtr.Zero) CFRelease(item);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private Task<bool> DeleteCore(string provider, string clientId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS() || !TryAccount(provider, clientId, out var account))
            return Task.FromResult(false);
        lock (sync)
        {
            var status = Find(account, out _, out var data, out var item);
            try
            {
                return Task.FromResult(status == NotFound || status == 0 && item != IntPtr.Zero &&
                    SecKeychainItemDelete(item) == 0);
            }
            finally
            {
                if (data != IntPtr.Zero) SecKeychainItemFreeContent(IntPtr.Zero, data);
                if (item != IntPtr.Zero) CFRelease(item);
            }
        }
    }

    internal static bool TryAccount(string provider, string clientId, out byte[] account)
    {
        account = [];
        if (!Regex.IsMatch(provider, @"\A[a-z][a-z0-9-]{0,31}\z") || string.IsNullOrWhiteSpace(clientId))
            return false;
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientId))).ToLowerInvariant();
        account = Encoding.UTF8.GetBytes(provider + ":" + fingerprint);
        return true;
    }

    internal static byte[] EncodeCredential(string refreshToken) =>
        JsonSerializer.SerializeToUtf8Bytes(new Credential(1, refreshToken));

    internal static OAuthStoredCredential DecodeCredential(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var credential = JsonSerializer.Deserialize<Credential>(bytes);
            return credential is { Version: 1 } && !string.IsNullOrWhiteSpace(credential.RefreshToken)
                ? new OAuthStoredCredential(OAuthStoreStatus.Found, credential.RefreshToken)
                : new OAuthStoredCredential(OAuthStoreStatus.Corrupt);
        }
        catch (JsonException)
        {
            return new OAuthStoredCredential(OAuthStoreStatus.Corrupt);
        }
    }

    private static int Find(byte[] account, out uint length, out IntPtr data, out IntPtr item) =>
        SecKeychainFindGenericPassword(IntPtr.Zero, (uint)Service.Length, Service,
            (uint)account.Length, account, out length, out data, out item);

    private sealed record Credential(int Version, string RefreshToken);

    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
        uint accountLength, byte[] account, out uint passwordLength, out IntPtr passwordData, out IntPtr item);
    [DllImport(Security)]
    private static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
        uint accountLength, byte[] account, uint passwordLength, byte[] password, out IntPtr item);
    [DllImport(Security)]
    private static extern int SecKeychainItemModifyAttributesAndData(IntPtr item, IntPtr attributes, uint length, byte[] data);
    [DllImport(Security)]
    private static extern int SecKeychainItemDelete(IntPtr item);
    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);
    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);
}
