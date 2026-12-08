using System.Collections.Concurrent;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using StoreExplorer.Backend.Models;

namespace StoreExplorer.Backend.Services;

public sealed class UserAccountService
{
    private const int MaxFailedLoginAttempts = 5;
    private const string PasskeyRpId = "storeexplorer.local";
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PasskeyChallengeTtl = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, UserAccountRecord> usersById = new();
    private readonly ConcurrentDictionary<string, Guid> userIdByEmail = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> passwordResetCodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Guid> userIdByCredentialId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PasskeyChallengeRecord> passkeyChallenges = new(StringComparer.Ordinal);
    private readonly PasswordHasher<UserAccountRecord> passwordHasher = new();

    public (bool IsSuccess, string? Error, UserSummaryDto? User) TryCreateUser(SignUpRequest request)
    {
        var email = NormalizeEmail(request.Email);
        var userName = request.UserName.Trim();

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(userName) || !IsValidEmail(email))
        {
            return (false, "A valid email and username are required.", null);
        }

        var user = new UserAccountRecord
        {
            Id = Guid.NewGuid(),
            Email = email,
            UserName = userName
        };

        user.PasswordHash = passwordHasher.HashPassword(user, request.Password);

        if (!userIdByEmail.TryAdd(email, user.Id))
        {
            return (false, "A user with this email already exists.", null);
        }

        usersById[user.Id] = user;
        return (true, null, ToSummary(user));
    }

    public (bool IsSuccess, string? Error, UserSummaryDto? User, bool IsLockedOut, int? RetryAfterSeconds) TryValidateCredentials(LoginRequest request)
    {
        if (!TryGetByEmail(request.Email, out var user))
        {
            return (false, "Invalid email or password.", null, false, null);
        }

        lock (user!.SyncRoot)
        {
            if (user.LockoutEndUtc is not null && user.LockoutEndUtc > DateTimeOffset.UtcNow)
            {
                var retryAfter = (int)Math.Ceiling((user.LockoutEndUtc.Value - DateTimeOffset.UtcNow).TotalSeconds);
                return (false, "Account temporarily locked due to failed sign-in attempts.", null, true, Math.Max(retryAfter, 1));
            }

            var result = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
            if (result == PasswordVerificationResult.Failed)
            {
                user.FailedLoginAttempts++;

                if (user.FailedLoginAttempts >= MaxFailedLoginAttempts)
                {
                    user.FailedLoginAttempts = 0;
                    user.LockoutEndUtc = DateTimeOffset.UtcNow.Add(LockoutDuration);
                    return (false, "Account temporarily locked due to failed sign-in attempts.", null, true, (int)LockoutDuration.TotalSeconds);
                }

                return (false, "Invalid email or password.", null, false, null);
            }

            if (result == PasswordVerificationResult.SuccessRehashNeeded)
            {
                user.PasswordHash = passwordHasher.HashPassword(user, request.Password);
            }

            user.FailedLoginAttempts = 0;
            user.LockoutEndUtc = null;

            return (true, null, ToSummary(user), false, null);
        }
    }

    public UserSummaryDto? GetSummaryById(Guid userId)
    {
        return usersById.TryGetValue(userId, out var user) ? ToSummary(user) : null;
    }

    public UserProfileDto? GetProfile(Guid userId)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return null;
        }

        lock (user.SyncRoot)
        {
            return new UserProfileDto(
                user.Id,
                user.Email,
                user.UserName,
                user.FavoriteStoreIds.ToArray(),
                user.RecentVisits.OrderByDescending(visit => visit.VisitedAtUtc).ToArray());
        }
    }

    public bool AddFavorite(Guid userId, Guid storeId)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return false;
        }

        lock (user.SyncRoot)
        {
            user.FavoriteStoreIds.Add(storeId);
            return true;
        }
    }

    public bool RemoveFavorite(Guid userId, Guid storeId)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return false;
        }

        lock (user.SyncRoot)
        {
            user.FavoriteStoreIds.Remove(storeId);
            return true;
        }
    }

    public IReadOnlyList<Guid>? GetFavoriteStoreIds(Guid userId)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return null;
        }

        lock (user.SyncRoot)
        {
            return user.FavoriteStoreIds.ToArray();
        }
    }

    public bool TryChangePassword(Guid userId, ChangePasswordRequest request, out string? error)
    {
        error = null;
        if (!usersById.TryGetValue(userId, out var user))
        {
            error = "User not found.";
            return false;
        }

        var oldPasswordValidation = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword);
        if (oldPasswordValidation == PasswordVerificationResult.Failed)
        {
            error = "Current password is incorrect.";
            return false;
        }

        if (string.Equals(request.CurrentPassword, request.NewPassword, StringComparison.Ordinal))
        {
            error = "New password must be different from current password.";
            return false;
        }

        user.PasswordHash = passwordHasher.HashPassword(user, request.NewPassword);
        return true;
    }

    public (bool IsSuccess, string? Error, string? Code) InitiatePasswordReset(string emailRaw)
    {
        var email = NormalizeEmail(emailRaw);
        if (string.IsNullOrWhiteSpace(email))
        {
            return (false, "A valid email is required.", null);
        }

        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        if (!userIdByEmail.ContainsKey(email))
        {
            // Return success with a generated code to prevent user enumeration
            return (true, null, code);
        }

        passwordResetCodes[email] = code;
        return (true, null, code);
    }

    public bool TryResetPassword(string emailRaw, string code, string newPassword, out string? error)
    {
        error = null;
        var email = NormalizeEmail(emailRaw);

        if (string.IsNullOrWhiteSpace(email) || !userIdByEmail.TryGetValue(email, out var userId) || !usersById.TryGetValue(userId, out var user))
        {
            error = "Invalid or expired reset code.";
            return false;
        }

        if (!passwordResetCodes.TryGetValue(email, out var storedCode) || !string.Equals(storedCode, code, StringComparison.Ordinal))
        {
            error = "Invalid or expired reset code.";
            return false;
        }

        user.PasswordHash = passwordHasher.HashPassword(user, newPassword);
        passwordResetCodes.TryRemove(email, out _);
        return true;
    }

    public bool AddRecentVisit(Guid userId, UserVisitDto visit)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return false;
        }

        lock (user.SyncRoot)
        {
            user.RecentVisits.Add(visit);

            // Keep the profile payload compact and focused on recent history.
            if (user.RecentVisits.Count > 30)
            {
                user.RecentVisits.RemoveRange(0, user.RecentVisits.Count - 30);
            }

            return true;
        }
    }

    public bool HasReviewedStore(Guid userId, Guid storeId)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return false;
        }

        lock (user.SyncRoot)
        {
            return user.RecentVisits.Any(visit => visit.StoreId == storeId);
        }
    }

    public PasskeyRegisterOptionsResponse? CreatePasskeyRegistrationOptions(Guid userId)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return null;
        }

        PruneExpiredPasskeyChallenges();
        var challengeId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var challengeBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        passkeyChallenges[challengeId] = new PasskeyChallengeRecord(
            challengeId,
            challengeBase64,
            "register",
            user.Id,
            DateTimeOffset.UtcNow.Add(PasskeyChallengeTtl));

        return new PasskeyRegisterOptionsResponse(
            challengeId,
            challengeBase64,
            PasskeyRpId,
            user.Id.ToString("N"),
            user.Email,
            user.UserName);
    }

    public (bool IsSuccess, string? Error, PasskeySummaryDto? Passkey) VerifyAndRegisterPasskey(
        Guid userId,
        PasskeyRegisterVerifyRequest request)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return (false, "User not found.", null);
        }

        if (string.IsNullOrWhiteSpace(request.CredentialId)
            || string.IsNullOrWhiteSpace(request.PublicKeySpkiBase64)
            || string.IsNullOrWhiteSpace(request.ChallengeId)
            || string.IsNullOrWhiteSpace(request.SignatureBase64))
        {
            return (false, "Incomplete passkey registration payload.", null);
        }

        if (!passkeyChallenges.TryRemove(request.ChallengeId, out var challenge)
            || !string.Equals(challenge.Purpose, "register", StringComparison.Ordinal)
            || challenge.UserId != userId
            || challenge.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            return (false, "Passkey challenge is invalid or expired.", null);
        }

        var credentialId = request.CredentialId.Trim();
        if (!TryVerifyPasskeySignature(request.PublicKeySpkiBase64, challenge.ChallengeBase64, credentialId, request.SignatureBase64, out var keyError))
        {
            return (false, keyError ?? "Invalid passkey signature.", null);
        }

        if (!userIdByCredentialId.TryAdd(credentialId, userId))
        {
            return (false, "This passkey credential is already registered.", null);
        }

        var deviceName = string.IsNullOrWhiteSpace(request.DeviceName)
            ? "Unnamed Device"
            : request.DeviceName.Trim();

        var record = new PasskeyCredentialRecord
        {
            CredentialId = credentialId,
            DeviceName = deviceName,
            PublicKeySpkiBase64 = request.PublicKeySpkiBase64.Trim(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        lock (user.SyncRoot)
        {
            user.Passkeys.Add(record);
            return (true, null, ToPasskeySummary(record));
        }
    }

    public PasskeyLoginOptionsResponse CreatePasskeyLoginOptions(PasskeyLoginOptionsRequest request)
    {
        PruneExpiredPasskeyChallenges();

        Guid? scopedUserId = null;
        var allowedCredentialIds = new List<string>();

        if (!string.IsNullOrWhiteSpace(request.Email) && TryGetByEmail(request.Email, out var userByEmail) && userByEmail is not null)
        {
            scopedUserId = userByEmail.Id;
            lock (userByEmail.SyncRoot)
            {
                allowedCredentialIds.AddRange(userByEmail.Passkeys.Select(p => p.CredentialId));
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.CredentialId)
            && userIdByCredentialId.TryGetValue(request.CredentialId.Trim(), out var credentialOwnerId)
            && usersById.TryGetValue(credentialOwnerId, out var userByCred))
        {
            scopedUserId = userByCred.Id;
            allowedCredentialIds.Add(request.CredentialId.Trim());
        }

        var challengeId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var challengeBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        passkeyChallenges[challengeId] = new PasskeyChallengeRecord(
            challengeId,
            challengeBase64,
            "login",
            scopedUserId,
            DateTimeOffset.UtcNow.Add(PasskeyChallengeTtl));

        return new PasskeyLoginOptionsResponse(
            challengeId,
            challengeBase64,
            PasskeyRpId,
            allowedCredentialIds);
    }

    public (bool IsSuccess, string? Error, UserSummaryDto? User, bool IsLockedOut, int? RetryAfterSeconds) VerifyPasskeyLogin(
        PasskeyLoginVerifyRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CredentialId)
            || string.IsNullOrWhiteSpace(request.ChallengeId)
            || string.IsNullOrWhiteSpace(request.SignatureBase64))
        {
            return (false, "Incomplete passkey assertion.", null, false, null);
        }

        if (!passkeyChallenges.TryRemove(request.ChallengeId, out var challenge)
            || !string.Equals(challenge.Purpose, "login", StringComparison.Ordinal)
            || challenge.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            return (false, "Passkey challenge is invalid or expired.", null, false, null);
        }

        var credentialId = request.CredentialId.Trim();
        if (!userIdByCredentialId.TryGetValue(credentialId, out var userId)
            || !usersById.TryGetValue(userId, out var user))
        {
            return (false, "Passkey not recognized. Sign in with password and register a passkey in Settings.", null, false, null);
        }

        if (challenge.UserId is not null && challenge.UserId.Value != userId)
        {
            return (false, "Passkey does not match the requested account.", null, false, null);
        }

        lock (user.SyncRoot)
        {
            if (user.LockoutEndUtc is not null && user.LockoutEndUtc > DateTimeOffset.UtcNow)
            {
                var retryAfter = (int)Math.Ceiling((user.LockoutEndUtc.Value - DateTimeOffset.UtcNow).TotalSeconds);
                return (false, "Account temporarily locked due to failed sign-in attempts.", null, true, Math.Max(retryAfter, 1));
            }

            var credential = user.Passkeys.FirstOrDefault(p => string.Equals(p.CredentialId, credentialId, StringComparison.Ordinal));
            if (credential is null)
            {
                return (false, "Passkey not recognized.", null, false, null);
            }

            if (!TryVerifyPasskeySignature(credential.PublicKeySpkiBase64, challenge.ChallengeBase64, credentialId, request.SignatureBase64, out _))
            {
                return (false, "Passkey verification failed.", null, false, null);
            }

            credential.LastUsedAtUtc = DateTimeOffset.UtcNow;
            credential.SignCount++;
            user.FailedLoginAttempts = 0;
            user.LockoutEndUtc = null;

            return (true, null, ToSummary(user), false, null);
        }
    }

    public IReadOnlyList<PasskeySummaryDto>? GetPasskeys(Guid userId)
    {
        if (!usersById.TryGetValue(userId, out var user))
        {
            return null;
        }

        lock (user.SyncRoot)
        {
            return user.Passkeys
                .OrderByDescending(p => p.CreatedAtUtc)
                .Select(ToPasskeySummary)
                .ToArray();
        }
    }

    public bool RemovePasskey(Guid userId, string credentialId)
    {
        if (string.IsNullOrWhiteSpace(credentialId) || !usersById.TryGetValue(userId, out var user))
        {
            return false;
        }

        var normalizedId = credentialId.Trim();
        lock (user.SyncRoot)
        {
            var removed = user.Passkeys.RemoveAll(p => string.Equals(p.CredentialId, normalizedId, StringComparison.Ordinal)) > 0;
            if (removed)
            {
                userIdByCredentialId.TryRemove(normalizedId, out _);
            }

            return removed;
        }
    }

    private void PruneExpiredPasskeyChallenges()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in passkeyChallenges)
        {
            if (pair.Value.ExpiresAtUtc <= now)
            {
                passkeyChallenges.TryRemove(pair.Key, out _);
            }
        }
    }

    private static bool TryVerifyPasskeySignature(
        string publicKeySpkiBase64,
        string challengeBase64,
        string credentialId,
        string signatureBase64,
        out string? error)
    {
        error = null;
        try
        {
            var publicKeyBytes = Convert.FromBase64String(publicKeySpkiBase64.Trim());
            var signatureBytes = Convert.FromBase64String(signatureBase64.Trim());
            var signedPayload = Encoding.UTF8.GetBytes($"{challengeBase64}:{credentialId}");

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKeyBytes, out _);
            if (ecdsa.KeySize != 256)
            {
                error = "Only ECDSA P-256 passkey public keys are supported.";
                return false;
            }

            return ecdsa.VerifyData(signedPayload, signatureBytes, HashAlgorithmName.SHA256);
        }
        catch (FormatException)
        {
            error = "Passkey key or signature is not valid base64.";
            return false;
        }
        catch (CryptographicException)
        {
            error = "Passkey public key could not be imported.";
            return false;
        }
    }

    private static PasskeySummaryDto ToPasskeySummary(PasskeyCredentialRecord record) =>
        new(record.CredentialId, record.DeviceName, record.CreatedAtUtc, record.LastUsedAtUtc);

    public static IReadOnlyList<string> ValidatePassword(string password)
    {
        var errors = new List<string>();

        if (password.Length < 12)
        {
            errors.Add("Password must be at least 12 characters long.");
        }

        if (!password.Any(char.IsUpper))
        {
            errors.Add("Password must contain at least one uppercase letter.");
        }

        if (!password.Any(char.IsLower))
        {
            errors.Add("Password must contain at least one lowercase letter.");
        }

        if (!password.Any(char.IsDigit))
        {
            errors.Add("Password must contain at least one digit.");
        }

        if (!password.Any(character => !char.IsLetterOrDigit(character)))
        {
            errors.Add("Password must contain at least one symbol.");
        }

        return errors;
    }

    private bool TryGetByEmail(string email, out UserAccountRecord? user)
    {
        user = null;

        var normalizedEmail = NormalizeEmail(email);
        if (!userIdByEmail.TryGetValue(normalizedEmail, out var userId))
        {
            return false;
        }

        return usersById.TryGetValue(userId, out user);
    }

    private static UserSummaryDto ToSummary(UserAccountRecord user)
    {
        return new UserSummaryDto(user.Id, user.Email, user.UserName);
    }

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static bool IsValidEmail(string email)
    {
        try
        {
            _ = new MailAddress(email);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private sealed class UserAccountRecord
    {
        public Guid Id { get; set; }

        public string Email { get; set; } = string.Empty;

        public string UserName { get; set; } = string.Empty;

        public string PasswordHash { get; set; } = string.Empty;

        public int FailedLoginAttempts { get; set; }

        public DateTimeOffset? LockoutEndUtc { get; set; }

        public HashSet<Guid> FavoriteStoreIds { get; } = [];

        public List<UserVisitDto> RecentVisits { get; } = [];

        public List<PasskeyCredentialRecord> Passkeys { get; } = [];

        public object SyncRoot { get; } = new();
    }

    private sealed class PasskeyCredentialRecord
    {
        public string CredentialId { get; set; } = string.Empty;

        public string DeviceName { get; set; } = string.Empty;

        public string PublicKeySpkiBase64 { get; set; } = string.Empty;

        public DateTimeOffset CreatedAtUtc { get; set; }

        public DateTimeOffset? LastUsedAtUtc { get; set; }

        public long SignCount { get; set; }
    }

    private sealed record PasskeyChallengeRecord(
        string ChallengeId,
        string ChallengeBase64,
        string Purpose,
        Guid? UserId,
        DateTimeOffset ExpiresAtUtc);
}