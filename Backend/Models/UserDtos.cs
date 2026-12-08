namespace StoreExplorer.Backend.Models;

public sealed record SignUpRequest(
    string Email,
    string UserName,
    string Password);

public sealed record LoginRequest(
    string Email,
    string Password);

public sealed record ChangePasswordRequest(
    string CurrentPassword,
    string NewPassword);

public sealed record CreateReviewRequest(
    int Rating,
    string Comment);

public sealed record UserSummaryDto(
    Guid Id,
    string Email,
    string UserName);

public sealed record AuthResponse(
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    UserSummaryDto User);

public sealed record UserVisitDto(
    Guid StoreId,
    string StoreName,
    int Rating,
    string Comment,
    DateTimeOffset VisitedAtUtc);

public sealed record UserProfileDto(
    Guid Id,
    string Email,
    string UserName,
    IReadOnlyList<Guid> FavoriteStoreIds,
    IReadOnlyList<UserVisitDto> RecentVisits);

public sealed record ForgotPasswordRequest(string Email);

public sealed record ResetPasswordRequest(
    string Email,
    string Code,
    string NewPassword);

public sealed record PasskeySummaryDto(
    string CredentialId,
    string DeviceName,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastUsedAtUtc);

public sealed record PasskeyRegisterOptionsResponse(
    string ChallengeId,
    string ChallengeBase64,
    string RpId,
    string UserId,
    string Email,
    string UserName);

public sealed record PasskeyRegisterVerifyRequest(
    string CredentialId,
    string DeviceName,
    string PublicKeySpkiBase64,
    string ChallengeId,
    string SignatureBase64);

public sealed record PasskeyLoginOptionsRequest(
    string? Email,
    string? CredentialId);

public sealed record PasskeyLoginOptionsResponse(
    string ChallengeId,
    string ChallengeBase64,
    string RpId,
    IReadOnlyList<string> AllowedCredentialIds);

public sealed record PasskeyLoginVerifyRequest(
    string CredentialId,
    string ChallengeId,
    string SignatureBase64);