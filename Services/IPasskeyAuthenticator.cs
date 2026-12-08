using System.Security.Cryptography;
using System.Text;

namespace StoreExplorer.Services;

public sealed record StoredPasskeyCredential(
    string CredentialId,
    string Email,
    string DeviceName,
    string PrivateKeyPkcs8Base64);

public interface IPasskeyAuthenticator
{
    Task<(bool Verified, string? Error)> VerifyUserPresenceAsync(string reason, CancellationToken cancellationToken = default);

    Task<StoredPasskeyCredential> CreateCredentialAsync(string email, string deviceName, CancellationToken cancellationToken = default);

    Task<StoredPasskeyCredential?> FindCredentialAsync(
        string? email,
        IReadOnlyList<string>? allowedCredentialIds = null,
        CancellationToken cancellationToken = default);

    Task RemoveCredentialAsync(string credentialId, CancellationToken cancellationToken = default);

    string SignChallenge(StoredPasskeyCredential credential, string challengeBase64);

    string ExportPublicKeySpkiBase64(StoredPasskeyCredential credential);

    string GetDefaultDeviceName();
}

/// <summary>
/// Pure .NET ECDSA P-256 passkey crypto helpers and in-memory store (used by unit tests and as fallback).
/// </summary>
public class InMemoryPasskeyAuthenticator : IPasskeyAuthenticator
{
    private readonly List<StoredPasskeyCredential> credentials = [];
    private readonly object syncRoot = new();

    public virtual Task<(bool Verified, string? Error)> VerifyUserPresenceAsync(string reason, CancellationToken cancellationToken = default) =>
        Task.FromResult<(bool, string?)>((true, null));

    public virtual Task<StoredPasskeyCredential> CreateCredentialAsync(string email, string deviceName, CancellationToken cancellationToken = default)
    {
        var credential = GenerateCredential(email, deviceName);
        lock (syncRoot)
        {
            credentials.RemoveAll(c => string.Equals(c.Email, credential.Email, StringComparison.OrdinalIgnoreCase));
            credentials.Add(credential);
        }

        return Task.FromResult(credential);
    }

    public virtual Task<StoredPasskeyCredential?> FindCredentialAsync(
        string? email,
        IReadOnlyList<string>? allowedCredentialIds = null,
        CancellationToken cancellationToken = default)
    {
        lock (syncRoot)
        {
            return Task.FromResult(SelectCredential(credentials, email, allowedCredentialIds));
        }
    }

    public virtual Task RemoveCredentialAsync(string credentialId, CancellationToken cancellationToken = default)
    {
        lock (syncRoot)
        {
            credentials.RemoveAll(c => string.Equals(c.CredentialId, credentialId, StringComparison.Ordinal));
        }

        return Task.CompletedTask;
    }

    public string SignChallenge(StoredPasskeyCredential credential, string challengeBase64) =>
        SignChallengeCore(credential, challengeBase64);

    public string ExportPublicKeySpkiBase64(StoredPasskeyCredential credential) =>
        ExportPublicKeySpkiBase64Core(credential);

    public virtual string GetDefaultDeviceName() => Environment.MachineName;

    public static StoredPasskeyCredential GenerateCredential(string email, string deviceName)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentialId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pkcs8Base64 = Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey());
        return new StoredPasskeyCredential(
            credentialId,
            email.Trim().ToLowerInvariant(),
            string.IsNullOrWhiteSpace(deviceName) ? "This Device" : deviceName.Trim(),
            pkcs8Base64);
    }

    public static string SignChallengeCore(StoredPasskeyCredential credential, string challengeBase64)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(credential.PrivateKeyPkcs8Base64), out _);
        var payload = Encoding.UTF8.GetBytes($"{challengeBase64}:{credential.CredentialId}");
        var signature = ecdsa.SignData(payload, HashAlgorithmName.SHA256);
        return Convert.ToBase64String(signature);
    }

    public static string ExportPublicKeySpkiBase64Core(StoredPasskeyCredential credential)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(credential.PrivateKeyPkcs8Base64), out _);
        return Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
    }

    public static StoredPasskeyCredential? SelectCredential(
        IReadOnlyList<StoredPasskeyCredential> allCredentials,
        string? email,
        IReadOnlyList<string>? allowedCredentialIds)
    {
        IEnumerable<StoredPasskeyCredential> query = allCredentials;

        if (!string.IsNullOrWhiteSpace(email))
        {
            var normalized = email.Trim().ToLowerInvariant();
            query = query.Where(c => string.Equals(c.Email, normalized, StringComparison.OrdinalIgnoreCase));
        }

        if (allowedCredentialIds is { Count: > 0 })
        {
            var allowed = new HashSet<string>(allowedCredentialIds, StringComparer.Ordinal);
            var matched = query.LastOrDefault(c => allowed.Contains(c.CredentialId));
            if (matched is not null)
            {
                return matched;
            }
        }

        return query.LastOrDefault();
    }
}
