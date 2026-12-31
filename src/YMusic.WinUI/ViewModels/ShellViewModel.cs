#nullable enable

using CommunityToolkit.Mvvm.ComponentModel;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

using CommunityToolkit.Mvvm.Input;
using System;
using System.Threading;
using System.Threading.Tasks;
using YMusic.WinUI.Views.Dialogs;

namespace YMusic.WinUI.ViewModels;

public sealed partial class ShellViewModel : BaseViewModel
{
    private readonly ICredentialStorageService _credentialStorage;
    private readonly IYandexMusicService _musicService;
    private readonly IUpdateService _updateService;
    private readonly INavigationService _navigationService;
    private readonly ISettingsService _settingsService;
    private CancellationTokenSource? _updateLoopCts;
    private string? _lastPromptedVersion;
    private UpdateInfo? _pendingModalUpdate;

    [ObservableProperty]
    private PlayerBarViewModel _playerBar;

    [ObservableProperty]
    private UserProfile? _currentUser;

    [ObservableProperty]
    private bool _isAuthenticated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemePreviewVisibility))]
    private bool _isThemePreviewModalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemePreviewImageSource))]
    private string _themePreviewImageUrl = string.Empty;

    [ObservableProperty]
    private string _themePreviewTitle = string.Empty;

    [ObservableProperty]
    private string _themePreviewAuthor = string.Empty;

    public Microsoft.UI.Xaml.Visibility ThemePreviewVisibility => IsThemePreviewModalOpen
        ? Microsoft.UI.Xaml.Visibility.Visible
        : Microsoft.UI.Xaml.Visibility.Collapsed;

    private string? _cachedThemePreviewUrl;
    private Microsoft.UI.Xaml.Media.ImageSource? _cachedThemePreviewSource;

    public Microsoft.UI.Xaml.Media.ImageSource? ThemePreviewImageSource
    {
        get
        {
            if (string.Equals(_cachedThemePreviewUrl, ThemePreviewImageUrl, StringComparison.Ordinal))
            {
                return _cachedThemePreviewSource;
            }
            _cachedThemePreviewUrl = ThemePreviewImageUrl;
            if (!string.IsNullOrWhiteSpace(ThemePreviewImageUrl) && Uri.TryCreate(ThemePreviewImageUrl, UriKind.Absolute, out var uri))
            {
                _cachedThemePreviewSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(uri)
                {
                    DecodePixelWidth = 360,
                    DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Logical
                };
            }
            else
            {
                _cachedThemePreviewSource = null;
            }
            return _cachedThemePreviewSource;
        }
    }

    [RelayCommand]
    public void OpenThemePreview(CommunityThemeItem? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.PreviewUrl)) return;
        ThemePreviewImageUrl = item.PreviewUrl;
        ThemePreviewTitle = item.Name;
        ThemePreviewAuthor = !string.IsNullOrWhiteSpace(item.Author) ? item.Author : (IsRussian ? "Сообщество" : "Community");
        IsThemePreviewModalOpen = true;
    }

    [RelayCommand]
    public void CloseThemePreview()
    {
        IsThemePreviewModalOpen = false;
        ThemePreviewImageUrl = string.Empty;
    }

    private bool IsRussian => Loc?.CurrentLanguage != "en";

    public string AccountNavItemTitle => IsAuthenticated
        ? (IsRussian ? "Профиль" : "Profile")
        : (IsRussian ? "Войти в аккаунт" : "Sign In");

    public string NavExploreText => IsRussian ? "Главное" : "Home";
    public string NavSearchText => IsRussian ? "Поиск" : "Search";
    public string NavWaveText => IsRussian ? "Моя волна" : "My Wave";
    public string NavLikesText => IsRussian ? "Любимые треки" : "Liked Tracks";
    public string NavPlaylistsText => IsRussian ? "Плейлисты и альбомы" : "Playlists & Albums";
    public string SearchPlaceholderText => IsRussian ? "Поиск музыки" : "Search music";

    public bool ShowWaveInNav => _settingsService.ShowWaveInNav;
    public bool ShowLikesInNav => _settingsService.ShowLikesInNav;
    public bool ShowPlaylistsInNav => _settingsService.ShowPlaylistsInNav;
    public bool ShowSearchInNav => _settingsService.ShowSearchInNav;

    public Microsoft.UI.Xaml.Visibility WaveNavVisibility => _settingsService.ShowWaveInNav ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility LikesNavVisibility => _settingsService.ShowLikesInNav ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility PlaylistsNavVisibility => _settingsService.ShowPlaylistsInNav ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility SearchNavVisibility => _settingsService.ShowSearchInNav ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    partial void OnCurrentUserChanged(UserProfile? value) => OnPropertyChanged(nameof(AccountNavItemTitle));
    partial void OnIsAuthenticatedChanged(bool value) => OnPropertyChanged(nameof(AccountNavItemTitle));

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(AccountNavItemTitle));
        OnPropertyChanged(nameof(NavExploreText));
        OnPropertyChanged(nameof(NavSearchText));
        OnPropertyChanged(nameof(NavWaveText));
        OnPropertyChanged(nameof(NavLikesText));
        OnPropertyChanged(nameof(NavPlaylistsText));
        OnPropertyChanged(nameof(SearchPlaceholderText));
    }

    public ShellViewModel(
        PlayerBarViewModel playerBar,
        ICredentialStorageService credentialStorage,
        IYandexMusicService musicService,
        IUpdateService updateService,
        INavigationService navigationService,
        ISettingsService settingsService)
    {
        _playerBar = playerBar;
        _credentialStorage = credentialStorage;
        _musicService = musicService;
        _updateService = updateService;
        _navigationService = navigationService;
        _settingsService = settingsService;
        _isAuthenticated = _credentialStorage.HasToken();

        _settingsService.SettingChanged += (s, prop) =>
        {
            RunOnUi(() =>
            {
                if (prop == nameof(ISettingsService.ShowWaveInNav))
                {
                    OnPropertyChanged(nameof(ShowWaveInNav));
                    OnPropertyChanged(nameof(WaveNavVisibility));
                }
                else if (prop == nameof(ISettingsService.ShowLikesInNav))
                {
                    OnPropertyChanged(nameof(ShowLikesInNav));
                    OnPropertyChanged(nameof(LikesNavVisibility));
                }
                else if (prop == nameof(ISettingsService.ShowPlaylistsInNav))
                {
                    OnPropertyChanged(nameof(ShowPlaylistsInNav));
                    OnPropertyChanged(nameof(PlaylistsNavVisibility));
                }
                else if (prop == nameof(ISettingsService.ShowSearchInNav))
                {
                    OnPropertyChanged(nameof(ShowSearchInNav));
                    OnPropertyChanged(nameof(SearchNavVisibility));
                }
            });
        };
    }

    public void StopBackgroundUpdateLoop()
    {
        try
        {
            _updateLoopCts?.Cancel();
            _updateLoopCts?.Dispose();
            _updateLoopCts = null;
        }
        catch { }
    }

    private async Task RunBackgroundUpdateCheckAsync(CancellationToken ct)
    {
        try
        {
            if (string.Equals(_settingsService.AutoUpdateMode, "manual", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var update = await _updateService.CheckForUpdatesAsync(ct).ConfigureAwait(false);
            if (!update.IsUpdateAvailable)
            {
                return;
            }

            if (string.Equals(update.LatestVersion, _settingsService.SkippedUpdateVersion, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (string.Equals(_lastPromptedVersion, update.LatestVersion, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            RunOnUi(() =>
            {
                try { App.GetService<ProfileViewModel>()?.SetAvailableUpdate(update); } catch { }
            });

            if (string.Equals(_settingsService.AutoUpdateMode, "auto", StringComparison.OrdinalIgnoreCase) &&
                update.IsVelopackUpdate &&
                !update.IsReadyToInstall)
            {
                try
                {
                    await _updateService.DownloadUpdateAsync(update, progress: null, ct).ConfigureAwait(false);
                    RunOnUi(() =>
                    {
                        try { App.GetService<ProfileViewModel>()?.SetAvailableUpdate(update); } catch { }
                    });
                }
                catch (Exception dlEx)
                {
                    System.Diagnostics.Debug.WriteLine($"[ShellViewModel] Background update download failed: {dlEx.Message}");
                }
            }

            if (ct.IsCancellationRequested) return;

            bool shown = await TryShowModalOnUiAsync(update).ConfigureAwait(false);
            if (shown)
            {
                _lastPromptedVersion = update.LatestVersion;
                _pendingModalUpdate = null;
            }
            else
            {
                _pendingModalUpdate = update;
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown cancellation
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ShellViewModel Update check error] {ex.Message}");
        }
    }

    private static Task<bool> TryShowModalOnUiAsync(UpdateInfo update)
    {
        var dq = App.MainDispatcherQueue;
        if (dq == null)
        {
            return Task.FromResult(false);
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool enqueued = dq.TryEnqueue(async () =>
        {
            try
            {
                bool result = await UpdateDialogHelper.ShowUpdateDialogAsync(update);
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ShellViewModel] Modal display error: {ex.Message}");
                tcs.TrySetResult(false);
            }
        });

        if (!enqueued)
        {
            tcs.TrySetResult(false);
        }

        return tcs.Task;
    }

    public void TryShowPendingUpdateModal()
    {
        var pending = _pendingModalUpdate;
        if (pending == null)
        {
            return;
        }

        if (string.Equals(pending.LatestVersion, _settingsService.SkippedUpdateVersion, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(_lastPromptedVersion, pending.LatestVersion, StringComparison.OrdinalIgnoreCase))
        {
            _pendingModalUpdate = null;
            return;
        }

        _ = Task.Run(async () =>
        {
            bool shown = await TryShowModalOnUiAsync(pending).ConfigureAwait(false);
            if (shown)
            {
                _lastPromptedVersion = pending.LatestVersion;
                if (ReferenceEquals(_pendingModalUpdate, pending))
                {
                    _pendingModalUpdate = null;
                }
            }
        });
    }

    public async Task InitializeAsync()
    {
        if (_credentialStorage.HasToken())
        {
            try
            {
                string? storedToken = _credentialStorage.GetToken();
                if (!string.IsNullOrWhiteSpace(storedToken))
                {
                    _musicService.SetOAuthToken(storedToken);
                }

                var profile = await _musicService.GetAccountStatusAsync();
                RunOnUi(() =>
                {
                    if (profile != null)
                    {
                        CurrentUser = profile;
                        IsAuthenticated = true;
                    }
                    else
                    {
                        // Maintain authentication if valid token is stored
                        IsAuthenticated = !string.IsNullOrWhiteSpace(_credentialStorage.GetToken());
                    }
                });

                if (profile != null)
                {
                    _ = _musicService.EnsureLikedTracksLoadedAsync();

                    RunOnUi(() =>
                    {
                        var profileVm = App.GetService<ProfileViewModel>();
                        _ = profileVm.InitializeAsync();
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ShellViewModel Initialize warning] {ex.Message}");
                RunOnUi(() => IsAuthenticated = !string.IsNullOrWhiteSpace(_credentialStorage.GetToken()));
            }
        }
        else
        {
            RunOnUi(() => IsAuthenticated = false);
        }

        // Check for updates in background (initial check + every 4 hours)
        StopBackgroundUpdateLoop();
        var cts = new CancellationTokenSource();
        _updateLoopCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2500, cts.Token).ConfigureAwait(false);
                await RunBackgroundUpdateCheckAsync(cts.Token).ConfigureAwait(false);

                using var timer = new PeriodicTimer(TimeSpan.FromHours(4));
                while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                {
                    await RunBackgroundUpdateCheckAsync(cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ShellViewModel Update loop error] {ex.Message}");
            }
        });
    }
}
