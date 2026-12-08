using System.Text.Json;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Storage;
#if IOS || MACCATALYST
using Foundation;
using LocalAuthentication;
#endif

namespace StoreExplorer.Services;

/// <summary>
/// Device-backed ECDSA P-256 passkey authenticator using SecureStorage (Keychain / Keystore / Credential Locker)
/// and native Touch ID / Face ID / device passcode user presence checks where available.
/// </summary>
public sealed class MauiPasskeyAuthenticator : IPasskeyAuthenticator
{
    private const string StorageKey = "storeexplorer_passkeys_v1";
    private readonly SemaphoreSlim storageLock = new(1, 1);

    public async Task<(bool Verified, string? Error)> VerifyUserPresenceAsync(string reason, CancellationToken cancellationToken = default)
    {
#if IOS || MACCATALYST
        using var context = new LAContext();
        if (context.CanEvaluatePolicy(LAPolicy.DeviceOwnerAuthentication, out _))
        {
            try
            {
                var (success, error) = await context.EvaluatePolicyAsync(
                    LAPolicy.DeviceOwnerAuthentication,
                    reason);

                if (success)
                {
                    return (true, null);
                }

                return (false, error?.LocalizedDescription ?? "Biometric or device verification was cancelled.");
            }
            catch (NSErrorException ex)
            {
                return (false, ex.Error?.LocalizedDescription ?? "Biometric verification failed.");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }
#endif
        await Task.CompletedTask;
        return (true, null);
    }

    public async Task<StoredPasskeyCredential> CreateCredentialAsync(string email, string deviceName, CancellationToken cancellationToken = default)
    {
        var credential = InMemoryPasskeyAuthenticator.GenerateCredential(email, deviceName);

        await storageLock.WaitAsync(cancellationToken);
        try
        {
            var list = await LoadAllUnsafeAsync();
            list.RemoveAll(c => string.Equals(c.Email, credential.Email, StringComparison.OrdinalIgnoreCase));
            list.Add(credential);
            await SaveAllUnsafeAsync(list);
            return credential;
        }
        finally
        {
            storageLock.Release();
        }
    }

    public async Task<StoredPasskeyCredential?> FindCredentialAsync(
        string? email,
        IReadOnlyList<string>? allowedCredentialIds = null,
        CancellationToken cancellationToken = default)
    {
        await storageLock.WaitAsync(cancellationToken);
        try
        {
            var list = await LoadAllUnsafeAsync();
            return InMemoryPasskeyAuthenticator.SelectCredential(list, email, allowedCredentialIds);
        }
        finally
        {
            storageLock.Release();
        }
    }

    public async Task RemoveCredentialAsync(string credentialId, CancellationToken cancellationToken = default)
    {
        await storageLock.WaitAsync(cancellationToken);
        try
        {
            var list = await LoadAllUnsafeAsync();
            if (list.RemoveAll(c => string.Equals(c.CredentialId, credentialId, StringComparison.Ordinal)) > 0)
            {
                await SaveAllUnsafeAsync(list);
            }
        }
        finally
        {
            storageLock.Release();
        }
    }

    public string SignChallenge(StoredPasskeyCredential credential, string challengeBase64) =>
        InMemoryPasskeyAuthenticator.SignChallengeCore(credential, challengeBase64);

    public string ExportPublicKeySpkiBase64(StoredPasskeyCredential credential) =>
        InMemoryPasskeyAuthenticator.ExportPublicKeySpkiBase64Core(credential);

    public string GetDefaultDeviceName()
    {
        var name = string.IsNullOrWhiteSpace(DeviceInfo.Current.Name)
            ? DeviceInfo.Current.Model
            : DeviceInfo.Current.Name;

        return $"{name} ({DeviceInfo.Current.Platform})";
    }

    private static async Task<List<StoredPasskeyCredential>> LoadAllUnsafeAsync()
    {
        string? json = null;
        try
        {
            json = await SecureStorage.Default.GetAsync(StorageKey);
        }
        catch
        {
            // Ad-hoc unsigned local macOS builds may lack Keychain entitlement; fall back to app preferences.
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            json = Preferences.Default.Get<string?>(StorageKey, null);
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<StoredPasskeyCredential>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static async Task SaveAllUnsafeAsync(List<StoredPasskeyCredential> credentials)
    {
        var json = JsonSerializer.Serialize(credentials);
        try
        {
            await SecureStorage.Default.SetAsync(StorageKey, json);
            Preferences.Default.Remove(StorageKey);
        }
        catch
        {
            Preferences.Default.Set(StorageKey, json);
        }
    }
}
