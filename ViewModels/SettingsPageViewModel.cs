using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StoreExplorer.Models;
using StoreExplorer.Services;
using Microsoft.Maui.Storage;
using Microsoft.Maui;
using StoreExplorer.Views;

namespace StoreExplorer.ViewModels;

public sealed partial class SettingsPageViewModel : ObservableObject
{
    private readonly UserApiService userApi = ServiceRegistry.UserApi;
    private readonly AuthApiService authApi = ServiceRegistry.AuthApi;
    private readonly AuthSession session = ServiceRegistry.AuthSession;

    private string currentPassword = string.Empty;
    private string newPassword = string.Empty;
    private bool isBusy;
    private string statusMessage = "Change password from here.";
    private string passkeyStatusMessage = "Register a passkey on this device for passwordless sign-in.";

    public SettingsPageViewModel()
    {
        session.SessionChanged += OnSessionChanged;
        ChangePasswordCommand = new AsyncRelayCommand(ChangePasswordAsync);
        RegisterPasskeyCommand = new AsyncRelayCommand(RegisterPasskeyAsync);
        RemovePasskeyCommand = new AsyncRelayCommand<PasskeySummaryDto?>(RemovePasskeyAsync);
        NavigateToLoginCommand = new AsyncRelayCommand(NavigateToLoginAsync);
        NavigateToSignUpCommand = new AsyncRelayCommand(NavigateToSignUpAsync);
    }

    public ObservableCollection<PasskeySummaryDto> Passkeys { get; } = new();

    public string CurrentPassword
    {
        get => currentPassword;
        set => SetProperty(ref currentPassword, value);
    }

    public string NewPassword
    {
        get => newPassword;
        set => SetProperty(ref newPassword, value);
    }

    public bool IsBusy
    {
        get => isBusy;
        set => SetProperty(ref isBusy, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        set => SetProperty(ref statusMessage, value);
    }

    public string PasskeyStatusMessage
    {
        get => passkeyStatusMessage;
        set => SetProperty(ref passkeyStatusMessage, value);
    }

    public IAsyncRelayCommand ChangePasswordCommand { get; }
    public IAsyncRelayCommand RegisterPasskeyCommand { get; }
    public IAsyncRelayCommand<PasskeySummaryDto?> RemovePasskeyCommand { get; }
    public IAsyncRelayCommand NavigateToLoginCommand { get; }
    public IAsyncRelayCommand NavigateToSignUpCommand { get; }

    private const string ThemePrefKey = "user_theme_is_dark";

    public bool IsAuthenticated => session.IsAuthenticated;

    public bool IsDarkTheme
    {
        get => Preferences.Get(ThemePrefKey, Application.Current?.RequestedTheme == AppTheme.Dark);
        set
        {
            Preferences.Set(ThemePrefKey, value);
            var app = Application.Current;
            if (app != null)
            {
                app.UserAppTheme = value ? AppTheme.Dark : AppTheme.Light;
            }
            OnPropertyChanged();
        }
    }

    public void RefreshState()
    {
        OnPropertyChanged(nameof(IsAuthenticated));
        OnPropertyChanged(nameof(IsDarkTheme));
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsAuthenticated));
    }

    public async Task ChangePasswordAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!session.IsAuthenticated)
        {
            StatusMessage = "You must be signed in to change your password.";
            return;
        }

        try
        {
            IsBusy = true;
            var result = await userApi.ChangePasswordAsync(new ChangePasswordRequest(CurrentPassword, NewPassword));
            StatusMessage = result.Message;
            if (result.IsSuccess)
            {
                CurrentPassword = string.Empty;
                NewPassword = string.Empty;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadPasskeysAsync()
    {
        if (!session.IsAuthenticated)
        {
            Passkeys.Clear();
            PasskeyStatusMessage = "Sign in to register a passkey on this device.";
            return;
        }

        try
        {
            var items = await authApi.GetPasskeysAsync();
            Passkeys.Clear();
            foreach (var item in items)
            {
                Passkeys.Add(item);
            }

            PasskeyStatusMessage = Passkeys.Count == 0
                ? "No passkeys registered yet."
                : $"{Passkeys.Count} passkey(s) registered.";
        }
        catch (Exception ex)
        {
            PasskeyStatusMessage = $"Unable to load passkeys: {ex.Message}";
        }
    }

    public async Task RegisterPasskeyAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!session.IsAuthenticated)
        {
            PasskeyStatusMessage = "Sign in first to register a passkey.";
            return;
        }

        try
        {
            IsBusy = true;
            var result = await authApi.RegisterPasskeyAsync();
            PasskeyStatusMessage = result.Message;
            if (result.IsSuccess)
            {
                await LoadPasskeysAsync();
            }
        }
        catch (Exception ex)
        {
            PasskeyStatusMessage = $"Passkey registration failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RemovePasskeyAsync(PasskeySummaryDto? passkey)
    {
        if (IsBusy || passkey is null)
        {
            return;
        }

        try
        {
            IsBusy = true;
            var result = await authApi.DeletePasskeyAsync(passkey.CredentialId);
            PasskeyStatusMessage = result.Message;
            if (result.IsSuccess)
            {
                Passkeys.Remove(passkey);
            }
        }
        catch (Exception ex)
        {
            PasskeyStatusMessage = $"Could not remove passkey: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static async Task NavigateToLoginAsync()
    {
        await Shell.Current.GoToAsync(nameof(LoginPage));
    }

    private static async Task NavigateToSignUpAsync()
    {
        await Shell.Current.GoToAsync(nameof(SignUpPage));
    }
}
