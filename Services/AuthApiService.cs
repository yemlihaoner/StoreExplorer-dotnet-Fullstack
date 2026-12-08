using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using StoreExplorer.Models;

namespace StoreExplorer.Services;

public sealed class AuthApiService
{
    private readonly HttpClient httpClient;
    private readonly AuthSession authSession;

    public AuthApiService(AuthSession authSession)
    {
        this.authSession = authSession;
        httpClient = new HttpClient
        {
            BaseAddress = ApiConfiguration.BaseAddress
        };
    }

    public AuthApiService(AuthSession authSession, HttpClient httpClient)
    {
        this.authSession = authSession;
        this.httpClient = httpClient;
    }

    public async Task<(bool IsSuccess, string Message)> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/auth/login", request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.Locked)
            {
                return (false, "Account temporarily locked due to failed sign-in attempts.");
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return (false, "Invalid email or password.");
            }

            return (false, $"Login failed ({(int)response.StatusCode}).");
        }

        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(cancellationToken: cancellationToken);
        if (auth is null)
        {
            return (false, "Login failed due to an invalid server response.");
        }

        authSession.Set(auth);
        return (true, "Logged in.");
    }

    public async Task<(bool IsSuccess, string Message)> SignUpAsync(SignUpRequest request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/auth/signup", request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            try
            {
                var errorObj = await response.Content.ReadFromJsonAsync<BackendErrorResponse>(cancellationToken: cancellationToken);
                if (errorObj != null)
                {
                    if (errorObj.errors != null && errorObj.errors.Count > 0)
                    {
                        return (false, string.Join("\n", errorObj.errors));
                    }
                    if (!string.IsNullOrWhiteSpace(errorObj.error))
                    {
                        return (false, errorObj.error);
                    }
                }
            }
            catch
            {
                // Fallback to parsing raw text
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                return (false, "A user with this email already exists.");
            }

            return (false, string.IsNullOrWhiteSpace(body) ? $"Signup failed ({(int)response.StatusCode})." : body);
        }

        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(cancellationToken: cancellationToken);
        if (auth is null)
        {
            return (false, "Signup failed due to an invalid server response.");
        }

        authSession.Set(auth);
        return (true, "Account created.");
    }

    public void Logout()
    {
        authSession.Clear();
    }

    public async Task<(bool IsSuccess, string Message, string? Code)> ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/auth/forgot-password", request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            try
            {
                var errorObj = await response.Content.ReadFromJsonAsync<BackendErrorResponse>(cancellationToken: cancellationToken);
                if (errorObj != null)
                {
                    if (!string.IsNullOrWhiteSpace(errorObj.error))
                    {
                        return (false, errorObj.error, null);
                    }
                }
            }
            catch { }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (false, "A user with this email was not found.", null);
            }
            return (false, $"Request failed ({(int)response.StatusCode}).", null);
        }

        var successObj = await response.Content.ReadFromJsonAsync<ForgotPasswordResponse>(cancellationToken: cancellationToken);
        return (true, successObj?.Message ?? "Reset code sent.", successObj?.Code);
    }

    public async Task<(bool IsSuccess, string Message)> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/auth/reset-password", request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            try
            {
                var errorObj = await response.Content.ReadFromJsonAsync<BackendErrorResponse>(cancellationToken: cancellationToken);
                if (errorObj != null)
                {
                    if (errorObj.errors != null && errorObj.errors.Count > 0)
                    {
                        return (false, string.Join("\n", errorObj.errors));
                    }
                    if (!string.IsNullOrWhiteSpace(errorObj.error))
                    {
                        return (false, errorObj.error);
                    }
                }
            }
            catch { }
            return (false, $"Password reset failed ({(int)response.StatusCode}).");
        }

        return (true, "Password has been reset successfully.");
    }

    public async Task<(bool IsSuccess, string Message, PasskeySummaryDto? Passkey)> RegisterPasskeyAsync(
        string? deviceName = null,
        CancellationToken cancellationToken = default)
    {
        if (!authSession.IsAuthenticated || string.IsNullOrWhiteSpace(authSession.AccessToken))
        {
            return (false, "Sign in first to register a passkey.", null);
        }

        var authenticator = ServiceRegistry.PasskeyAuthenticator;
        var verified = await authenticator.VerifyUserPresenceAsync(
            "Verify your identity to create a passkey for Store Explorer.",
            cancellationToken);
        if (!verified.Verified)
        {
            return (false, verified.Error ?? "Passkey verification was cancelled.", null);
        }

        using var optionsRequest = CreateAuthorizedRequest(HttpMethod.Post, "api/auth/passkey/register/options");
        var optionsResponse = await httpClient.SendAsync(optionsRequest, cancellationToken);
        if (!optionsResponse.IsSuccessStatusCode)
        {
            return (false, await ReadErrorMessageAsync(optionsResponse, "Could not start passkey registration.", cancellationToken), null);
        }

        var options = await optionsResponse.Content.ReadFromJsonAsync<PasskeyRegisterOptionsResponse>(cancellationToken: cancellationToken);
        if (options is null)
        {
            return (false, "Invalid passkey registration options from server.", null);
        }

        var resolvedDeviceName = string.IsNullOrWhiteSpace(deviceName)
            ? authenticator.GetDefaultDeviceName()
            : deviceName.Trim();

        var credential = await authenticator.CreateCredentialAsync(options.Email, resolvedDeviceName, cancellationToken);
        var publicKeySpkiBase64 = authenticator.ExportPublicKeySpkiBase64(credential);
        var signatureBase64 = authenticator.SignChallenge(credential, options.ChallengeBase64);

        var verifyPayload = new PasskeyRegisterVerifyRequest(
            credential.CredentialId,
            credential.DeviceName,
            publicKeySpkiBase64,
            options.ChallengeId,
            signatureBase64);

        using var verifyRequest = CreateAuthorizedRequest(HttpMethod.Post, "api/auth/passkey/register/verify", verifyPayload);
        var verifyResponse = await httpClient.SendAsync(verifyRequest, cancellationToken);
        if (!verifyResponse.IsSuccessStatusCode)
        {
            await authenticator.RemoveCredentialAsync(credential.CredentialId, cancellationToken);
            return (false, await ReadErrorMessageAsync(verifyResponse, "Passkey registration failed.", cancellationToken), null);
        }

        var summary = await verifyResponse.Content.ReadFromJsonAsync<PasskeySummaryDto>(cancellationToken: cancellationToken);
        return (true, $"Passkey registered for {credential.DeviceName}.", summary);
    }

    public async Task<(bool IsSuccess, string Message)> LoginWithPasskeyAsync(
        string? email = null,
        CancellationToken cancellationToken = default)
    {
        var authenticator = ServiceRegistry.PasskeyAuthenticator;
        var localCredential = await authenticator.FindCredentialAsync(email, cancellationToken: cancellationToken);
        if (localCredential is null)
        {
            return (false, string.IsNullOrWhiteSpace(email)
                ? "No passkey found on this device. Sign in with password and register a passkey in Settings."
                : $"No passkey found on this device for {email.Trim()}.");
        }

        var optionsResponse = await httpClient.PostAsJsonAsync(
            "api/auth/passkey/login/options",
            new PasskeyLoginOptionsRequest(
                string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
                localCredential.CredentialId),
            cancellationToken);

        if (!optionsResponse.IsSuccessStatusCode)
        {
            return (false, await ReadErrorMessageAsync(optionsResponse, "Could not start passkey sign-in.", cancellationToken));
        }

        var options = await optionsResponse.Content.ReadFromJsonAsync<PasskeyLoginOptionsResponse>(cancellationToken: cancellationToken);
        if (options is null)
        {
            return (false, "Invalid passkey login challenge from server.");
        }

        var selectedCredential = await authenticator.FindCredentialAsync(email, options.AllowedCredentialIds, cancellationToken)
            ?? localCredential;

        var verified = await authenticator.VerifyUserPresenceAsync(
            $"Sign in to Store Explorer as {selectedCredential.Email}.",
            cancellationToken);
        if (!verified.Verified)
        {
            return (false, verified.Error ?? "Passkey verification was cancelled.");
        }

        var signatureBase64 = authenticator.SignChallenge(selectedCredential, options.ChallengeBase64);
        var verifyResponse = await httpClient.PostAsJsonAsync(
            "api/auth/passkey/login/verify",
            new PasskeyLoginVerifyRequest(selectedCredential.CredentialId, options.ChallengeId, signatureBase64),
            cancellationToken);

        if (!verifyResponse.IsSuccessStatusCode)
        {
            if (verifyResponse.StatusCode == HttpStatusCode.Locked)
            {
                return (false, "Account temporarily locked due to failed sign-in attempts.");
            }

            return (false, await ReadErrorMessageAsync(verifyResponse, "Passkey sign-in failed.", cancellationToken));
        }

        var auth = await verifyResponse.Content.ReadFromJsonAsync<AuthResponse>(cancellationToken: cancellationToken);
        if (auth is null)
        {
            return (false, "Passkey sign-in failed due to an invalid server response.");
        }

        authSession.Set(auth);
        return (true, "Signed in with passkey.");
    }

    public async Task<IReadOnlyList<PasskeySummaryDto>> GetPasskeysAsync(CancellationToken cancellationToken = default)
    {
        if (!authSession.IsAuthenticated || string.IsNullOrWhiteSpace(authSession.AccessToken))
        {
            return [];
        }

        using var request = CreateAuthorizedRequest(HttpMethod.Get, "api/auth/passkey");
        var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return [];
        }

        return await response.Content.ReadFromJsonAsync<List<PasskeySummaryDto>>(cancellationToken: cancellationToken) ?? [];
    }

    public async Task<(bool IsSuccess, string Message)> DeletePasskeyAsync(
        string credentialId,
        CancellationToken cancellationToken = default)
    {
        if (!authSession.IsAuthenticated || string.IsNullOrWhiteSpace(authSession.AccessToken))
        {
            return (false, "Sign in to manage passkeys.");
        }

        using var request = CreateAuthorizedRequest(HttpMethod.Delete, $"api/auth/passkey/{Uri.EscapeDataString(credentialId)}");
        var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return (false, await ReadErrorMessageAsync(response, "Could not remove passkey.", cancellationToken));
        }

        await ServiceRegistry.PasskeyAuthenticator.RemoveCredentialAsync(credentialId, cancellationToken);
        return (true, "Passkey removed.");
    }

    private HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string relativeUrl, object? jsonBody = null)
    {
        var request = new HttpRequestMessage(method, relativeUrl);
        if (!string.IsNullOrWhiteSpace(authSession.AccessToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authSession.AccessToken);
        }

        if (jsonBody is not null)
        {
            request.Content = JsonContent.Create(jsonBody);
        }

        return request;
    }

    private static async Task<string> ReadErrorMessageAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            var errorObj = await response.Content.ReadFromJsonAsync<BackendErrorResponse>(cancellationToken: cancellationToken);
            if (errorObj is not null)
            {
                if (errorObj.errors is { Count: > 0 })
                {
                    return string.Join("\n", errorObj.errors);
                }

                if (!string.IsNullOrWhiteSpace(errorObj.error))
                {
                    return errorObj.error;
                }
            }
        }
        catch
        {
            // Fall through to status code message.
        }

        return $"{fallback} ({(int)response.StatusCode}).";
    }
}

internal sealed record BackendErrorResponse(List<string>? errors, string? error);
internal sealed record ForgotPasswordResponse(string Message, string Code);
