using System.Reflection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using YMusic.WinUI.Helpers;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;
using YMusic.WinUI.ViewModels;
using YMusic.WinUI.Views.Navigation;
using YMusic.WinUI.Views.Pages;

namespace YMusic.WinUI.Views;

public sealed partial class ShellWindow : Window
{
    public ShellViewModel ViewModel { get; }
    public Grid WindowRootGrid => RootGrid;
    private readonly PinnedNavManager _pinnedNavManager;
    private readonly INavigationService _navigation = App.GetService<INavigationService>();

    internal void UpdateHistoryButtons() => AppTitleBar.IsBackButtonEnabled = _navigation.CanGoBack;

    private void AppTitleBar_BackRequested(TitleBar sender, object args)
        => _navigation.GoBack();

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ViewModel.IsThemePreviewModalOpen) return;
        var kind = e.GetCurrentPoint(RootGrid).Properties.PointerUpdateKind;
        if (kind == Microsoft.UI.Input.PointerUpdateKind.XButton1Pressed && _navigation.GoBack() ||
            kind == Microsoft.UI.Input.PointerUpdateKind.XButton2Pressed && _navigation.GoForward())
            e.Handled = true;
    }

    private void History_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ViewModel.IsThemePreviewModalOpen) return;
        args.Handled = sender.Key == Windows.System.VirtualKey.Left ? _navigation.GoBack() : _navigation.GoForward();
    }


    public ShellWindow()
    {
        InitializeComponent();

        ViewModel = App.GetService<ShellViewModel>();

        _pinnedNavManager = new PinnedNavManager(
            NavView,
            App.GetService<IPinnedItemsService>(),
            () => ViewModel.IsAuthenticated,
            NavigateToTag,
            DispatcherQueue);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (System.IO.File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }
        else
        {
            AppWindow.SetIcon("Assets/AppIcon.ico");
        }

        InitializeWindowState();

        if (Content is FrameworkElement rootElement)
        {
            rootElement.KeyDown += (s, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Escape)
                {
                    if (ViewModel.IsThemePreviewModalOpen)
                    {
                        ViewModel.CloseThemePreview();
                        e.Handled = true;
                        return;
                    }
                    if (_pinnedNavManager.IsDragging)
                    {
                        _pinnedNavManager.CancelDrag();
                        e.Handled = true;
                        return;
                    }
                    if (ViewModel.PlayerBar.IsNowPlayingDrawerOpen)
                    {
                        ViewModel.PlayerBar.IsNowPlayingDrawerOpen = false;
                        e.Handled = true;
                    }
                }
                else if (e.Key == Windows.System.VirtualKey.F11)
                {
                    ToggleFullScreen();
                    e.Handled = true;
                }
                else if (e.Key == Windows.System.VirtualKey.Space && rootElement.XamlRoot != null)
                {
                    var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(rootElement.XamlRoot);
                    if (focused is not TextBox && focused is not PasswordBox && focused is not AutoSuggestBox && focused is not RichEditBox)
                    {
                        if (ViewModel.PlayerBar.HasTrack)
                        {
                            ViewModel.PlayerBar.TogglePlayPauseCommand.Execute(null);
                            e.Handled = true;
                        }
                    }
                }
                else if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                {
                    if (e.Key == Windows.System.VirtualKey.Right)
                    {
                        if (ViewModel.PlayerBar.HasTrack)
                        {
                            ViewModel.PlayerBar.NextCommand.Execute(null);
                            e.Handled = true;
                        }
                    }
                    else if (e.Key == Windows.System.VirtualKey.Left)
                    {
                        if (ViewModel.PlayerBar.HasTrack)
                        {
                            ViewModel.PlayerBar.PreviousCommand.Execute(null);
                            e.Handled = true;
                        }
                    }
                    else if (e.Key == Windows.System.VirtualKey.L)
                    {
                        if (ViewModel.PlayerBar.HasTrack)
                        {
                            ViewModel.PlayerBar.ToggleLikeCommand.Execute(null);
                            e.Handled = true;
                        }
                    }
                    else if (e.Key == Windows.System.VirtualKey.F || e.Key == Windows.System.VirtualKey.K)
                    {
                        NavigateToTag("Search");
                        NavAutoSuggestBox?.Focus(FocusState.Programmatic);
                        e.Handled = true;
                    }
                }
                else if (e.Key == Windows.System.VirtualKey.L && rootElement.XamlRoot != null)
                {
                    var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(rootElement.XamlRoot);
                    if (focused is not TextBox && focused is not PasswordBox && focused is not AutoSuggestBox && focused is not RichEditBox)
                    {
                        if (ViewModel.PlayerBar.HasTrack)
                        {
                            ViewModel.PlayerBar.ToggleNowPlayingDrawerCommand.Execute(null);
                            e.Handled = true;
                        }
                    }
                }
            };
        }

        UpdateTitleBarButtonColors(false);
        UpdatePlayerBarVisibility();

        ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsAuthenticated))
            {
                DispatcherQueue.TryEnqueue(UpdatePlayerBarVisibility);
            }
        };

        var searchVm = App.GetService<SearchViewModel>();
        if (searchVm != null)
        {
            searchVm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(SearchViewModel.Query))
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (NavAutoSuggestBox != null && NavAutoSuggestBox.Text != searchVm.Query)
                        {
                            NavAutoSuggestBox.Text = searchVm.Query ?? string.Empty;
                        }
                    });
                }
            };
        }

        ViewModel.PlayerBar.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(PlayerBarViewModel.IsNowPlayingDrawerOpen))
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    bool isOpen = ViewModel.PlayerBar.IsNowPlayingDrawerOpen;
                    if (isOpen)
                    {
                        UpdatePlayerBarVisibility();
                        AppTitleBar.Opacity = 0.0;
                        AppTitleBar.IsHitTestVisible = false;
                        NowPlayingDrawer.UpdateTitleBarInsets();
                        NowPlayingDrawer.AnimateOpen();
                        NowPlayingDrawer.UpdateLayout();
                        SetTitleBar(NowPlayingDrawer.TitleBarDragRegion);
                        NowPlayingDrawer.UpdateDragPassthroughRegions();
                        UpdateTitleBarButtonColors(true);
                    }
                    else
                    {
                        // Smoothly animate drawer closed, keeping DWM title bar stable without compositor lag
                        NowPlayingDrawer.AnimateClose(() =>
                        {
                            UpdatePlayerBarVisibility();
                            ResetTitleBar();
                        });
                    }
                });
            }
        };

        var loginVm = App.GetService<LoginViewModel>();
        loginVm.LoginSucceeded += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _navigation.ResetHistory();
                ViewModel.IsAuthenticated = true;
                ViewModel.CurrentUser = loginVm.CurrentUser;
                searchVm?.SwitchAccount(loginVm.CurrentUser?.UserId);
                UpdatePlayerBarVisibility();
                _pinnedNavManager.RefreshPinnedMenuItems();
                NavView.SelectedItem = NavItemExplore;
                NavigateToTag("Explore");
            });
        };
        loginVm.LoggedOut += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _navigation.ResetHistory();
                ViewModel.IsAuthenticated = false;
                ViewModel.CurrentUser = null;
                searchVm?.SwitchAccount(null);
                App.GetService<ExploreViewModel>()?.Reset();
                App.GetService<LikedTracksViewModel>()?.Reset();
                App.GetService<PlaylistsViewModel>()?.Reset();
                UpdatePlayerBarVisibility();
                _pinnedNavManager.RefreshPinnedMenuItems();
                NavView.SelectedItem = NavItemAccount;
                NavigateToTag("Account");
            });
        };

        var trayService = App.GetService<ITrayNotificationService>();
        var settingsService = App.GetService<ISettingsService>();
        trayService.Initialize(this);
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                trayService.InitializeThumbnailButtons();
            }
        };

        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange) CaptureWindowState();
            if ((args.DidPresenterChange || args.DidSizeChange) && ViewModel.PlayerBar.IsNowPlayingDrawerOpen)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (ViewModel.PlayerBar.IsNowPlayingDrawerOpen)
                    {
                        NowPlayingDrawer.UpdateTitleBarInsets();
                        NowPlayingDrawer.UpdateFullscreenIcon();
                        NowPlayingDrawer.UpdateDragPassthroughRegions();
                    }
                });
            }
        };

        AppWindow.Closing += (sender, args) =>
        {
            CaptureWindowState();
            SaveWindowState();
            if (!trayService.IsExplicitExit && settingsService.MinimizeToTrayOnClose)
            {
                args.Cancel = true;
                trayService.MinimizeToTray();
                App.GetService<IAudioPlayerService>()?.RequestSaveState();
                return;
            }

            try
            {
                SetTitleBar(null);
            }
            catch { }

            try
            {
                App.GetService<IAudioPlayerService>()?.SaveCurrentState();
            }
            catch { }
        };

        Closed += (_, _) =>
        {
            try
            {
                SetTitleBar(null);
            }
            catch { }

            try
            {
                searchVm?.FlushHistory();
                App.ShutdownServices();
            }
            catch { }

            try
            {
                _pinnedNavManager.Dispose();
            }
            catch { }

            try
            {
                Application.Current.Exit();
            }
            catch { }

            Environment.Exit(0);
        };

        _navigation.Initialize(this);
        RootGrid.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Root_PointerPressed), true);
        foreach (var key in new[] { Windows.System.VirtualKey.Left, Windows.System.VirtualKey.Right })
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Menu };
            accelerator.Invoked += History_Invoked;
            _historyKeys.Add(accelerator);
            RootGrid.KeyboardAccelerators.Add(accelerator);
        }

        _pinnedNavManager.Initialize();
        _pinnedNavManager.RefreshPinnedMenuItems();

        SetupThemeDragAndDrop();
        InitializeNavigation();
    }

    private async void InitializeNavigation()
    {
        try
        {
            var settingsService = App.GetService<ISettingsService>();
            ApplyTheme(settingsService.AppTheme);
            ApplyFont(settingsService.AppFont);

            await ViewModel.InitializeAsync();
            if (ViewModel.IsAuthenticated)
                App.GetService<SearchViewModel>().SwitchAccount(ViewModel.CurrentUser?.UserId);


            if (ViewModel.IsAuthenticated)
            {
                NavView.SelectedItem = NavItemExplore;
                NavigateToTag("Explore");
            }
            else
            {
                NavView.SelectedItem = NavItemAccount;
                NavigateToTag("Account");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ShellWindow] InitializeNavigation error: {ex.Message}");
        }
    }

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (_pinnedNavManager.IsRebuilding || _pinnedNavManager.IsDragging || (DateTime.UtcNow - _pinnedNavManager.LastDragEndTime) < TimeSpan.FromMilliseconds(700))
        {
            return;
        }

        string? tag = (args.InvokedItemContainer as NavigationViewItem)?.Tag?.ToString();

        if (string.IsNullOrEmpty(tag))
        {
            if (args.IsSettingsInvoked ||
                ReferenceEquals(args.InvokedItemContainer, NavItemAccount) ||
                ReferenceEquals(args.InvokedItem, NavItemAccount))
            {
                tag = "Account";
            }
            else if (ReferenceEquals(args.InvokedItemContainer, NavItemExplore) || ReferenceEquals(args.InvokedItem, NavItemExplore))
            {
                tag = "Explore";
            }
            else if (ReferenceEquals(args.InvokedItemContainer, NavItemSearch) || ReferenceEquals(args.InvokedItem, NavItemSearch))
            {
                tag = "Search";
            }
            else if (ReferenceEquals(args.InvokedItemContainer, NavItemLikes) || ReferenceEquals(args.InvokedItem, NavItemLikes))
            {
                tag = "Likes";
            }
            else if (ReferenceEquals(args.InvokedItemContainer, NavItemPlaylists) || ReferenceEquals(args.InvokedItem, NavItemPlaylists))
            {
                tag = "Playlists";
            }
            else if (args.InvokedItem != null)
            {
                string itemStr = args.InvokedItem.ToString() ?? string.Empty;
                tag = itemStr switch
                {
                    "Explore" or "Главное" or "Home" => "Explore",
                    "Search" or "Поиск" => "Search",
                    "My Wave" or "Моя волна" or "Wave" => "Wave",
                    "Liked Tracks" or "Любимые треки" or "Likes" => "Likes",
                    "Playlists" or "Playlists & Albums" or "Плейлисты и альбомы" or "Плейлисты" => "Playlists",
                    "Account" or "Account / Sign In" or "Профиль" or "Profile" or "Войти в аккаунт" or "Sign In" => "Account",
                    _ => null
                };
            }
        }

        if (string.IsNullOrEmpty(tag))
        {
            return;
        }

        if (tag == "Explore" && ContentFrame.Content is ExplorePage explorePage && explorePage.ViewModel.IsDetailOpen)
        {
            explorePage.ViewModel.CloseDetail();
            return;
        }

        if (tag == "Playlists" && ContentFrame.Content is PlaylistsPage playlistsPage && playlistsPage.ViewModel.IsDetailOpen)
        {
            playlistsPage.ViewModel.ShowLibrary();
            return;
        }

        NavigateToTag(tag);
    }

    private void NavAutoSuggestBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is AutoSuggestBox box)
        {
            UpdateNavAutoSuggestBoxSuggestions(box);
            if (!string.IsNullOrEmpty(box.Text))
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    var textBox = FindVisualChild<TextBox>(box);
                    textBox?.SelectAll();
                });
            }
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private void NavAutoSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            string query = sender.Text ?? string.Empty;

            UpdateNavAutoSuggestBoxSuggestions(sender);

            if (!string.IsNullOrEmpty(query))
            {
                if (CurrentPageTag != "Search")
                {
                    NavigateToTag("Search");
                    sender.Focus(FocusState.Programmatic);
                }
            }

            var searchVm = App.GetService<SearchViewModel>();
            if (searchVm != null && searchVm.Query != query)
            {
                searchVm.Query = query;
            }
        }
    }

    private void UpdateNavAutoSuggestBoxSuggestions(AutoSuggestBox? box)
    {
        if (box == null) return;
        var searchVm = App.GetService<SearchViewModel>();
        if (searchVm == null) return;

        string query = box.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(query))
        {
            box.ItemsSource = searchVm.RecentQueries.ToList();
        }
        else
        {
            box.ItemsSource = searchVm.RecentQueries
                .Where(q => q.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    private void NavAutoSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string chosen)
        {
            sender.Text = chosen;
            if (CurrentPageTag != "Search")
            {
                NavigateToTag("Search");
            }
            var searchVm = App.GetService<SearchViewModel>();
            searchVm?.SetQueryAndSearch(chosen);
        }
    }

    private void NavAutoSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        string query = args.QueryText?.Trim() ?? string.Empty;
        if (CurrentPageTag != "Search")
        {
            NavigateToTag("Search");
        }
        if (!string.IsNullOrWhiteSpace(query))
        {
            var searchVm = App.GetService<SearchViewModel>();
            searchVm?.SetQueryAndSearch(query);
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_pinnedNavManager.IsRebuilding || _pinnedNavManager.IsDragging || (DateTime.UtcNow - _pinnedNavManager.LastDragEndTime) < TimeSpan.FromMilliseconds(250))
        {
            return;
        }

        if (args.IsSettingsSelected)
        {
            NavigateToTag("Account");
            return;
        }

        if (args.SelectedItem is NavigationViewItem item)
        {
            string? tag = item.Tag?.ToString();
            if (string.IsNullOrEmpty(tag))
            {
                if (ReferenceEquals(item, NavItemAccount)) tag = "Account";
                else if (ReferenceEquals(item, NavItemExplore)) tag = "Explore";
                else if (ReferenceEquals(item, NavItemSearch)) tag = "Search";
                else if (ReferenceEquals(item, NavItemLikes)) tag = "Likes";
                else if (ReferenceEquals(item, NavItemPlaylists)) tag = "Playlists";
            }
            NavigateToTag(tag);
        }
    }

    public void NavigateToTag(string? tag)
    {
        if (string.IsNullOrEmpty(tag))
        {
            return;
        }

        if (tag.StartsWith("playlist:"))
        {
            var parts = tag.Split(':');
            if (parts.Length == 3 && long.TryParse(parts[1], out long uid) && int.TryParse(parts[2], out int kind))
            {
                var pinned = App.GetService<IPinnedItemsService>()?.GetPinnedItems().FirstOrDefault(p => p.Key == tag);
                var playlist = new Playlist
                {
                    Uid = uid,
                    Kind = kind,
                    Title = pinned?.Title ?? "Playlist",
                    Cover = pinned?.CoverUrl != null ? new Cover { Uri = pinned.CoverUrl } : null,
                    IsPinned = true
                };
                _ = App.GetService<INavigationService>().NavigateToPlaylistAsync(playlist, isFromPinned: true);
                return;
            }
        }
        else if (tag.StartsWith("album:"))
        {
            var parts = tag.Split(':');
            if (parts.Length == 2 && long.TryParse(parts[1], out long albumId))
            {
                var pinned = App.GetService<IPinnedItemsService>()?.GetPinnedItems().FirstOrDefault(p => p.Key == tag);
                var album = new Album
                {
                    Id = albumId,
                    Title = pinned?.Title ?? string.Empty,
                    CoverUri = pinned?.CoverUrl,
                    IsPinned = true
                };
                _ = App.GetService<INavigationService>().NavigateToAlbumAsync(album, isFromPinned: true);
                return;
            }
        }

        bool isUpdatesTarget = tag.Equals("Account:Updates", StringComparison.OrdinalIgnoreCase) ||
                               tag.Equals("Settings:Updates", StringComparison.OrdinalIgnoreCase);

        Type? targetPage = tag switch
        {
            "Explore" => typeof(ExplorePage),
            "Search" => typeof(SearchPage),
            "Wave" => typeof(WavePage),
            "Likes" => typeof(LikedTracksPage),
            "Playlists" => typeof(PlaylistsPage),
            "Account" or "Account:Updates" => ViewModel.IsAuthenticated ? typeof(ProfilePage) : typeof(LoginPage),
            "Profile" => typeof(ProfilePage),
            "Settings" or "Settings:Updates" => typeof(ProfilePage),
            "Artist" => typeof(ArtistPage),
            _ => null
        };

        if (targetPage != null)
        {
            try
            {
                if (tag != "Artist") _navigation.Record(new NavigationEntry(tag));
                NavigationViewItem? navItem = tag switch
                {
                    "Explore" => NavItemExplore,
                    "Search" => NavItemSearch,
                    "Wave" => NavItemWave,
                    "Likes" => NavItemLikes,
                    "Playlists" => NavItemPlaylists,
                    "Account" or "Profile" or "Settings" or "Account:Updates" or "Settings:Updates" => NavItemAccount,
                    _ => null
                };
                if (navItem != null && !ReferenceEquals(NavView.SelectedItem, navItem))
                {
                    NavView.SelectedItem = navItem;
                }
                else if (navItem == null)
                {
                    NavView.SelectedItem = null;
                }

                if (ContentFrame.CurrentSourcePageType != targetPage)
                {
                    if (tag == "Playlists")
                    {
                        var playlistsVm = App.GetService<PlaylistsViewModel>();
                        if (playlistsVm != null && playlistsVm.IsDetailOpen)
                        {
                            playlistsVm.ShowLibrary();
                        }
                    }
                    else if (tag == "Explore")
                    {
                        var exploreVm = App.GetService<ExploreViewModel>();
                        if (exploreVm != null && exploreVm.IsDetailOpen)
                        {
                            exploreVm.CloseDetail();
                        }
                    }

                    ContentFrame.Navigate(targetPage, isUpdatesTarget ? "Updates" : null, new EntranceNavigationTransitionInfo());
                }
                else if (isUpdatesTarget && ContentFrame.Content is ProfilePage profilePageUpdates)
                {
                    profilePageUpdates.ScrollToUpdates();
                }
                else if ((tag == "Account" || tag == "Profile") && ContentFrame.Content is ProfilePage profilePage)
                {
                    var profileVm = App.GetService<ProfileViewModel>();
                    if (profileVm != null && profileVm.SelectedCategoryIndex != 1)
                    {
                        profileVm.SelectedCategoryIndex = 1;
                    }
                    profilePage.ScrollToTop();
                }
                else if (tag == "Playlists" && ContentFrame.Content is PlaylistsPage playlistsPage)
                {
                    var playlistsVm = App.GetService<PlaylistsViewModel>();
                    if (playlistsVm != null && playlistsVm.IsDetailOpen)
                    {
                        playlistsVm.ShowLibrary();
                        playlistsPage.AnimateToBrowse();
                    }
                }
                else if (tag == "Explore" && ContentFrame.Content is ExplorePage explorePage)
                {
                    var exploreVm = App.GetService<ExploreViewModel>();
                    if (exploreVm != null && exploreVm.IsDetailOpen)
                    {
                        exploreVm.CloseDetail();
                        explorePage.AnimateToBrowse();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Navigation Error] {ex}");
                try
                {
                    string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    string dir = Path.Combine(appData, "YMusic");
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "app_debug.log"), $"[NavigateToTag Exception]: {ex}\n");
                }
                catch { }
            }
        }
    }

    public string? CurrentPageTag => ContentFrame.CurrentSourcePageType switch
    {
        Type t when t == typeof(ExplorePage) => "Explore",
        Type t when t == typeof(SearchPage) => "Search",
        Type t when t == typeof(WavePage) => "Wave",
        Type t when t == typeof(LikedTracksPage) => "Likes",
        Type t when t == typeof(PlaylistsPage) => "Playlists",
        Type t when t == typeof(LoginPage) || t == typeof(ProfilePage) => "Account",
        Type t when t == typeof(ArtistPage) => "Artist",
        _ => null
    };

    public void ApplyTheme(string theme)
    {
        var themeService = App.GetService<IThemeService>();
        if (themeService != null)
        {
            themeService.ApplyTheme(theme);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                RootGrid.RequestedTheme = theme switch
                {
                    "Light" => ElementTheme.Light,
                    "Default" => ElementTheme.Default,
                    _ => ElementTheme.Dark
                };
            });
        }
    }

    public void ApplyFont(string font)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            FontFamily newFont = font switch
            {
                "System" => new FontFamily("Segoe UI Variable Display, Segoe UI"),
                "YandexSans" => new FontFamily("ms-appx:///Assets/Fonts/YSText-Regular.ttf#YS Text"),
                _ => new FontFamily("ms-appx:///Assets/Fonts/Inter.ttf#Inter")
            };

            NavView.FontFamily = newFont;
            ContentFrame.FontFamily = newFont;
            BottomPlayerBar.FontFamily = newFont;
            NowPlayingDrawer.FontFamily = newFont;

            try
            {
                App.Current.Resources["ContentControlThemeFontFamily"] = newFont;
            }
            catch { }
        });
    }

    public async Task NavigateToArtistAsync(Artist artist)
    {
        App.GetService<PlayerBarViewModel>().IsNowPlayingDrawerOpen = false;

        var artistVm = App.GetService<ArtistViewModel>();
        string? currentTag = CurrentPageTag;
        if (!string.IsNullOrEmpty(currentTag))
        {
            artistVm.PreviousPageTag = currentTag;
        }

        NavView.SelectedItem = null;
        if (ContentFrame.CurrentSourcePageType != typeof(ArtistPage))
        {
            ContentFrame.Navigate(typeof(ArtistPage), null, new EntranceNavigationTransitionInfo());
        }
        (ContentFrame.Content as ArtistPage)?.ResetScroll();

        _navigation.Record(new NavigationEntry("Artist", artist.Id, Title: artist.Name));
        await artistVm.LoadArtistAsync(artist);
    }

    public async Task NavigateToArtistByIdAsync(long artistId, string? artistName = null)
    {
        App.GetService<PlayerBarViewModel>().IsNowPlayingDrawerOpen = false;

        var artistVm = App.GetService<ArtistViewModel>();
        string? currentTag = CurrentPageTag;
        if (!string.IsNullOrEmpty(currentTag))
        {
            artistVm.PreviousPageTag = currentTag;
        }

        NavView.SelectedItem = null;
        if (ContentFrame.CurrentSourcePageType != typeof(ArtistPage))
        {
            ContentFrame.Navigate(typeof(ArtistPage), null, new EntranceNavigationTransitionInfo());
        }
        (ContentFrame.Content as ArtistPage)?.ResetScroll();

        _navigation.Record(new NavigationEntry("Artist", artistId, Title: artistName));
        await artistVm.LoadArtistByIdAsync(artistId, artistName);
    }

    public void SelectPlaylistsTab()
    {
        NavView.SelectedItem = NavItemPlaylists;
        NavigateToTag("Playlists");
    }

    public void ClearNavSelection()
    {
        NavView.SelectedItem = null;
    }

    public void SelectPinnedItem(string tag)
    {
        var item = NavView.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag?.ToString() == tag);
        if (item != null)
        {
            NavView.SelectedItem = item;
        }
        else
        {
            NavView.SelectedItem = null;
        }
    }

    public bool IsPlaylistsPageActive => ContentFrame.CurrentSourcePageType == typeof(PlaylistsPage);

    public void EnsurePlaylistsPageVisible()
    {
        if (ContentFrame.CurrentSourcePageType != typeof(PlaylistsPage))
        {
            ContentFrame.Navigate(typeof(PlaylistsPage), null, new EntranceNavigationTransitionInfo());
        }
    }

    public PlaylistsPage? CurrentPlaylistsPage => ContentFrame.Content as PlaylistsPage;

    private void UpdatePlayerBarVisibility()
    {
        bool show = ViewModel.IsAuthenticated && !ViewModel.PlayerBar.IsNowPlayingDrawerOpen;
        BottomPlayerBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool IsFullScreen => AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;

    public void ToggleFullScreen()
    {
        if (AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
        {
            AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Default);
        }
        else
        {
            AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
        }

        if (ViewModel.PlayerBar.IsNowPlayingDrawerOpen)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                NowPlayingDrawer.UpdateTitleBarInsets();
                NowPlayingDrawer.UpdateFullscreenIcon();
                NowPlayingDrawer.UpdateDragPassthroughRegions();
            });
        }
    }

    private void UpdateTitleBarButtonColors(bool isLyricsMode)
    {
        if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
        {
            var titleBar = AppWindow.TitleBar;
            if (isLyricsMode)
            {
                titleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
                titleBar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
                titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 235, 235, 235);
                titleBar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
                titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(35, 255, 255, 255);
                titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(55, 255, 255, 255);
                titleBar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
            }
            else
            {
                titleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
                titleBar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
                titleBar.ButtonForegroundColor = null;
                titleBar.ButtonHoverForegroundColor = null;
                titleBar.ButtonHoverBackgroundColor = null;
                titleBar.ButtonPressedBackgroundColor = null;
                titleBar.ButtonPressedForegroundColor = null;
            }
        }
    }

    public void ResetTitleBar()
    {
        NowPlayingDrawer.ClearDragPassthroughRegions();
        SetTitleBar(AppTitleBar);
        AppTitleBar.Opacity = 1.0;
        AppTitleBar.IsHitTestVisible = true;
        UpdateTitleBarButtonColors(false);
    }

    private void SetupThemeDragAndDrop()
    {
        RootGrid.DragOver += (s, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                bool isEn = App.Loc?.CurrentLanguage == "en";
                e.DragUIOverride.Caption = isEn ? "Install theme in WinYandex" : "Установить тему в WinYandex";
                e.DragUIOverride.IsCaptionVisible = true;
                e.DragUIOverride.IsContentVisible = true;
            }
        };

        RootGrid.Drop += async (s, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var def = e.GetDeferral();
                try
                {
                    var items = await e.DataView.GetStorageItemsAsync();
                    foreach (var item in items)
                    {
                        if (item is Windows.Storage.StorageFile file)
                        {
                            string ext = System.IO.Path.GetExtension(file.Path).ToLowerInvariant();
                            if (ext is ".wytheme" or ".zip" or ".json")
                            {
                                var customThemeService = App.GetService<ICustomThemeService>();
                                if (customThemeService != null)
                                {
                                    var imported = await customThemeService.ImportThemeFileAsync(file.Path);
                                    if (imported != null)
                                    {
                                        var themeService = App.GetService<IThemeService>();
                                        themeService?.ApplyTheme($"custom:{imported.Id}");
                                        bool isEn = App.Loc?.CurrentLanguage == "en";
                                        ViewModel.PlayerBar.ShowToast(isEn
                                            ? $"Theme \"{imported.Name}\" installed and applied!"
                                            : $"Тема «{imported.Name}» установлена и применена!");
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[ShellWindow] DragAndDrop error: {ex.Message}");
                }
                finally
                {
                    def.Complete();
                }
            }
        };
    }

    private string? _activeCustomBgPath;
    private double _activeCustomBgOpacity;
    private Windows.UI.Color? _activeCustomBgBaseColor;

    public void SetCustomBackground(string? imagePath, double backgroundOpacity, Windows.UI.Color? baseColor)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (!string.IsNullOrEmpty(imagePath) && System.IO.File.Exists(imagePath))
                {
                    _activeCustomBgPath = imagePath;
                    _activeCustomBgOpacity = backgroundOpacity;
                    _activeCustomBgBaseColor = baseColor;

                    CustomBackgroundImage.Source = new BitmapImage(new Uri(imagePath))
                    {
                        DecodePixelWidth = 1920,
                        DecodePixelType = DecodePixelType.Logical
                    };

                    double opacity = Math.Clamp(backgroundOpacity, 0.05, 1.0);
                    CustomBackgroundImage.Opacity = opacity;

                    var tint = baseColor ?? Windows.UI.Color.FromArgb(255, 18, 18, 21);
                    byte dimmerAlpha = (byte)Math.Clamp((int)(220 - (1.0 - opacity) * 80), 90, 245);
                    CustomBackgroundDimmer.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(dimmerAlpha, tint.R, tint.G, tint.B));

                    CustomBackgroundLayer.Visibility = Visibility.Visible;
                }
                else
                {
                    _activeCustomBgPath = null;
                    _activeCustomBgBaseColor = null;
                    CustomBackgroundLayer.Visibility = Visibility.Collapsed;
                    CustomBackgroundImage.Source = null;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ShellWindow] SetCustomBackground error: {ex.Message}");
            }
        });
    }

    public void OnMinimizedToTray()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (CustomBackgroundImage.Source != null)
                {
                    CustomBackgroundImage.Source = null;
                }
                if (!ViewModel.PlayerBar.IsNowPlayingDrawerOpen)
                {
                    NowPlayingDrawer.ReleaseHiddenBitmaps();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ShellWindow] OnMinimizedToTray error: {ex.Message}");
            }
        });
    }

    public void OnRestoredFromTray()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (!string.IsNullOrEmpty(_activeCustomBgPath) &&
                    CustomBackgroundImage.Source == null &&
                    System.IO.File.Exists(_activeCustomBgPath))
                {
                    CustomBackgroundImage.Source = new BitmapImage(new Uri(_activeCustomBgPath))
                    {
                        DecodePixelWidth = 1920,
                        DecodePixelType = DecodePixelType.Logical
                    };
                    CustomBackgroundLayer.Visibility = Visibility.Visible;
                }

                ViewModel.TryShowPendingUpdateModal();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ShellWindow] OnRestoredFromTray error: {ex.Message}");
            }
        });
    }

    private void ThemePreviewBackdrop_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        ViewModel.CloseThemePreview();
    }

    private void CloseThemePreview_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CloseThemePreview();
    }
}
