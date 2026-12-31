#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services;
using YMusic.WinUI.Services.Implementations;
using YMusic.WinUI.Services.Interfaces;
using YMusic.WinUI.ViewModels;

namespace YMusic.WinUI.Helpers;

public static class TrackMenuHelper
{
    public static readonly DependencyProperty TrackProperty =
        DependencyProperty.RegisterAttached(
            "Track",
            typeof(Track),
            typeof(TrackMenuHelper),
            new PropertyMetadata(null, OnTrackChanged));

    public static Track? GetTrack(DependencyObject obj) => (Track?)obj.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject obj, Track? value) => obj.SetValue(TrackProperty, value);

    public static readonly DependencyProperty MoreMenuTrackProperty =
        DependencyProperty.RegisterAttached(
            "MoreMenuTrack",
            typeof(Track),
            typeof(TrackMenuHelper),
            new PropertyMetadata(null, OnMoreMenuTrackChanged));

    public static Track? GetMoreMenuTrack(DependencyObject obj) => (Track?)obj.GetValue(MoreMenuTrackProperty);
    public static void SetMoreMenuTrack(DependencyObject obj, Track? value) => obj.SetValue(MoreMenuTrackProperty, value);

    private static readonly DependencyProperty CachedMoreButtonProperty =
        DependencyProperty.RegisterAttached("CachedMoreButton", typeof(Button), typeof(TrackMenuHelper), new PropertyMetadata(null));

    private static readonly DependencyProperty IsPointerOverRowProperty =
        DependencyProperty.RegisterAttached("IsPointerOverRow", typeof(bool), typeof(TrackMenuHelper), new PropertyMetadata(false));

    private static readonly DependencyProperty IsFocusInRowProperty =
        DependencyProperty.RegisterAttached("IsFocusInRow", typeof(bool), typeof(TrackMenuHelper), new PropertyMetadata(false));

    private static readonly DependencyProperty IsMoreFlyoutOpenProperty =
        DependencyProperty.RegisterAttached("IsMoreFlyoutOpen", typeof(bool), typeof(TrackMenuHelper), new PropertyMetadata(false));

    private static readonly DependencyProperty RowOwnerProperty =
        DependencyProperty.RegisterAttached("RowOwner", typeof(FrameworkElement), typeof(TrackMenuHelper), new PropertyMetadata(null));

    private static void OnTrackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement element)
        {
            element.ContextRequested -= Element_ContextRequested;
            element.PointerEntered -= Row_PointerEntered;
            element.PointerExited -= Row_PointerExited;
            element.GotFocus -= Row_GotFocus;
            element.LostFocus -= Row_LostFocus;
            element.ClearValue(CachedMoreButtonProperty);
            element.SetValue(IsPointerOverRowProperty, false);
            element.SetValue(IsFocusInRowProperty, false);

            if (e.NewValue is Track)
            {
                element.ContextRequested += Element_ContextRequested;
                element.PointerEntered += Row_PointerEntered;
                element.PointerExited += Row_PointerExited;
                element.GotFocus += Row_GotFocus;
                element.LostFocus += Row_LostFocus;
            }
        }
    }

    private static void OnMoreMenuTrackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Button btn)
        {
            btn.Click -= MoreButton_Click;
            btn.GotFocus -= MoreButton_GotFocus;
            btn.LostFocus -= MoreButton_LostFocus;

            if (e.NewValue is Track)
            {
                btn.Click += MoreButton_Click;
                btn.GotFocus += MoreButton_GotFocus;
                btn.LostFocus += MoreButton_LostFocus;
                if (btn.OpacityTransition == null)
                {
                    btn.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
                }
                if (!(bool)btn.GetValue(IsMoreFlyoutOpenProperty))
                {
                    var row = (FrameworkElement?)btn.GetValue(RowOwnerProperty);
                    bool keepVisible = row != null && ((bool)row.GetValue(IsPointerOverRowProperty) || (bool)row.GetValue(IsFocusInRowProperty));
                    btn.Opacity = keepVisible ? 1.0 : 0.0;
                }
            }
            else
            {
                btn.Opacity = 0.0;
                btn.ClearValue(RowOwnerProperty);
            }
        }
    }

    private static void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var track = GetMoreMenuTrack(btn);
        if (track == null) return;

        var flyout = CreateMenuFlyout(track);
        btn.SetValue(IsMoreFlyoutOpenProperty, true);
        btn.Opacity = 1.0;

        flyout.Closed += (_, _) =>
        {
            btn.SetValue(IsMoreFlyoutOpenProperty, false);
            var row = (FrameworkElement?)btn.GetValue(RowOwnerProperty);
            if (row != null)
            {
                UpdateMoreButtonVisibility(row);
            }
            else if (btn.FocusState == FocusState.Unfocused)
            {
                btn.Opacity = 0.0;
            }
        };

        flyout.ShowAt(btn, new FlyoutShowOptions
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            ShowMode = FlyoutShowMode.Standard
        });
    }

    private static void MoreButton_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
        {
            btn.Opacity = 1.0;
        }
    }

    private static void MoreButton_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
        {
            var row = (FrameworkElement?)btn.GetValue(RowOwnerProperty);
            if (row != null)
            {
                UpdateMoreButtonVisibility(row);
            }
            else if (!(bool)btn.GetValue(IsMoreFlyoutOpenProperty))
            {
                btn.Opacity = 0.0;
            }
        }
    }

    private static void Row_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement row)
        {
            row.SetValue(IsPointerOverRowProperty, true);
            UpdateMoreButtonVisibility(row);
        }
    }

    private static void Row_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement row)
        {
            row.SetValue(IsPointerOverRowProperty, false);
            UpdateMoreButtonVisibility(row);
        }
    }

    private static void Row_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement row)
        {
            row.SetValue(IsFocusInRowProperty, true);
            UpdateMoreButtonVisibility(row);
        }
    }

    private static void Row_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement row)
        {
            row.SetValue(IsFocusInRowProperty, false);
            UpdateMoreButtonVisibility(row);
        }
    }

    private static void UpdateMoreButtonVisibility(FrameworkElement row)
    {
        var btn = FindOrGetMoreButton(row);
        if (btn == null) return;

        bool visible = (bool)row.GetValue(IsPointerOverRowProperty) ||
                       (bool)row.GetValue(IsFocusInRowProperty) ||
                       (bool)btn.GetValue(IsMoreFlyoutOpenProperty);
        btn.Opacity = visible ? 1.0 : 0.0;
    }

    private static Button? FindOrGetMoreButton(FrameworkElement row)
    {
        if (row.GetValue(CachedMoreButtonProperty) is Button cached)
        {
            return cached;
        }

        var found = FindDescendantMoreButton(row);
        if (found != null)
        {
            row.SetValue(CachedMoreButtonProperty, found);
            found.SetValue(RowOwnerProperty, row);
        }
        return found;
    }

    private static Button? FindDescendantMoreButton(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button b && GetMoreMenuTrack(b) != null)
            {
                return b;
            }
            var nested = FindDescendantMoreButton(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static void Element_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement element) return;
        var track = GetTrack(element);
        if (track == null) return;

        var flyout = CreateMenuFlyout(track);
        if (args.TryGetPosition(element, out Point point))
        {
            flyout.ShowAt(element, new FlyoutShowOptions
            {
                Position = point,
                ShowMode = FlyoutShowMode.Standard
            });
        }
        else
        {
            flyout.ShowAt(element);
        }
        args.Handled = true;
    }

    public static MenuFlyout CreateMenuFlyout(Track track)
    {
        var flyout = new MenuFlyout();
        var loc = App.Loc;
        bool isEn = loc?.CurrentLanguage == "en";

        string GetLoc(string key, string fallback) =>
            loc?[key] is { } v && !string.IsNullOrEmpty(v) && v != key ? v : fallback;

        var musicService = App.GetService<IYandexMusicService>();
        var audioPlayer = App.GetService<IAudioPlayerService>();
        var playerVm = App.GetService<PlayerBarViewModel>();
        var waveVm = App.GetService<WaveViewModel>();
        var fckService = App.GetService<IFckCensorService>();

        var session = musicService.SessionToken;
        bool isDisliked = track.IsDisliked || musicService.IsTrackDisliked(track.Id);
        bool isLiked = track.IsLiked || musicService.IsTrackLiked(track.Id);
        bool isReplaced = track.IsReplaced || fckService.IsReplaced(track.Id);

        // 1. Start Wave by Track
        var startWaveItem = new MenuFlyoutItem
        {
            Text = GetLoc("Wave_ByTrack", isEn ? "My Wave by track" : "Моя волна по треку"),
            Icon = new FontIcon
            {
                Glyph = "\uE93E",
                Foreground = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
            }
        };
        startWaveItem.Click += async (s, e) =>
        {
            try
            {
                await waveVm.StartWaveForTrackAsync(track).ConfigureAwait(false);
                playerVm.ShowToast(isEn
                    ? $"My Wave tuned to \"{track.Title}\""
                    : $"Моя волна настроена по треку «{track.Title}»");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StartWave Error] {ex.Message}");
            }
        };
        flyout.Items.Add(startWaveItem);

        // 2. Play Next
        var playNextItem = new MenuFlyoutItem
        {
            Text = GetLoc("TrackMenu_PlayNext", isEn ? "Play next" : "Слушать следующим"),
            Icon = new FontIcon { Glyph = "\uE892" }
        };
        playNextItem.Click += (s, e) =>
        {
            audioPlayer.PlayNext(track);
            playerVm.ShowToast(GetLoc("TrackToast_PlayNext", isEn ? "Will play next" : "Трек будет воспроизведён следующим"));
        };
        flyout.Items.Add(playNextItem);

        // 3. Add to Queue
        var addToQueueItem = new MenuFlyoutItem
        {
            Text = GetLoc("TrackMenu_AddToQueue", isEn ? "Add to end of queue" : "В конец очереди"),
            Icon = new FontIcon { Glyph = "\uEA37" }
        };
        addToQueueItem.Click += (s, e) =>
        {
            audioPlayer.AppendToQueue(new[] { track });
            playerVm.ShowToast(GetLoc("TrackToast_AddedToQueue", isEn ? "Added to queue" : "Трек добавлен в конец очереди"));
        };
        flyout.Items.Add(addToQueueItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 4. Like / Unlike Toggle
        var likeItem = new MenuFlyoutItem
        {
            Text = isLiked
                ? (isEn ? "Unlike" : "Удалить из избранного")
                : (isEn ? "Add to favorites" : "В избранное"),
            Icon = new FontIcon
            {
                Glyph = isLiked ? "\uEB52" : "\uEB51",
                Foreground = isLiked
                    ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 51, 102))
                    : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            }
        };
        likeItem.Click += async (s, e) =>
        {
            try
            {
                bool saved = isLiked
                    ? await musicService.UnlikeTrackAsync(track.LibraryTrackId, session)
                    : await musicService.LikeTrackAsync(track.LibraryTrackId, session);
                if (session.IsCancellationRequested) return;
                if (!saved)
                {
                    playerVm.ShowToast(GetLoc("TrackToast_LikeChangeFailed", isEn ? "Couldn't update favorites" : "Не удалось обновить избранное"));
                    return;
                }

                track.IsLiked = !isLiked;
                playerVm.ShowToast(isLiked
                    ? GetLoc("TrackToast_Unliked", isEn ? "Removed from favorites" : "Удалено из избранного")
                    : GetLoc("TrackToast_Liked", isEn ? "Added to favorites" : "Добавлено в избранное"));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TrackMenu Like Error] {ex.Message}");
            }
        };
        flyout.Items.Add(likeItem);

        // 5. Dislike / Undislike Toggle
        var dislikeItem = new MenuFlyoutItem
        {
            Text = isDisliked
                ? GetLoc("TrackMenu_Undislike", isEn ? "Remove from disliked" : "Убрать из «Не нравится»")
                : GetLoc("TrackMenu_Dislike", isEn ? "I don't like it" : "Не нравится"),
            Icon = new FontIcon
            {
                Glyph = isDisliked ? "\uE006" : "\uE1E0",
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 85, 85))
            }
        };
        dislikeItem.Click += async (s, e) =>
        {
            try
            {
                bool wasLiked = musicService.IsTrackLiked(track.Id);
                bool saved = isDisliked
                    ? await musicService.UndislikeTrackAsync(track.Id, session)
                    : await musicService.DislikeTrackAsync(track.LibraryTrackId, session);
                if (session.IsCancellationRequested) return;
                if (!saved)
                {
                    playerVm.ShowToast(!isDisliked && wasLiked && !musicService.IsTrackLiked(track.Id)
                        ? (isEn ? "Dislike failed. Check whether the track is still in favorites."
                                : "Не удалось поставить дизлайк. Проверьте, остался ли трек в избранном.")
                        : (isEn ? "Couldn't update dislikes" : "Не удалось обновить отметку «Не нравится»"));
                    return;
                }
                if (isDisliked)
                {
                    playerVm.ShowToast(GetLoc("TrackToast_Undisliked", isEn ? "Removed from disliked" : "Удалено из «Не нравится»"));
                }
                else
                {
                    if (Track.IsSameTrackId(audioPlayer.CurrentTrack?.Id, track.Id))
                    {
                        if (audioPlayer.CurrentPlaybackMode == PlaybackMode.Wave)
                        {
                            App.GetService<WaveViewModel>()?.NotifyTrackDisliked(track);
                        }
                        playerVm.ShowToast(GetLoc("TrackToast_Disliked", isEn ? "Track disliked & skipped" : "Не нравится (трек скрыт и пропущен)"));
                        await audioPlayer.NextAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        playerVm.ShowToast(GetLoc("TrackToast_Disliked_NoSkip", isEn ? "Track disliked" : "Не нравится (трек скрыт)"));
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TrackMenu Dislike Error] {ex.Message}");
            }
        };
        flyout.Items.Add(dislikeItem);

        // 6. Add to Playlist (Submenu)
        var addToPlaylistItem = new MenuFlyoutSubItem
        {
            Text = GetLoc("TrackMenu_AddToPlaylist", isEn ? "Add to playlist" : "Добавить в плейлист"),
            Icon = new FontIcon { Glyph = "\uE8F4" }
        };
        addToPlaylistItem.Items.Add(new MenuFlyoutItem
        {
            Text = GetLoc("TrackMenu_LoadingPlaylists", isEn ? "Loading playlists..." : "Загрузка плейлистов..."),
            IsEnabled = false
        });

        // Populate playlist subitem on open
        flyout.Opening += async (s, e) =>
        {
            try
            {
                var playlists = await playerVm.GetUserPlaylistsAsync();
                if (session.IsCancellationRequested) return;
                addToPlaylistItem.Items.Clear();

                if (playlists == null || playlists.Count == 0)
                {
                    addToPlaylistItem.Items.Add(new MenuFlyoutItem
                    {
                        Text = GetLoc("TrackMenu_NoPlaylists", isEn ? "No playlists found" : "Плейлисты не найдены"),
                        IsEnabled = false
                    });
                    return;
                }

                foreach (var pl in playlists)
                {
                    var plItem = new MenuFlyoutItem
                    {
                        Text = pl.Title,
                        Icon = new FontIcon { Glyph = "\uE8F4" }
                    };
                    plItem.Click += async (senderPl, argsPl) =>
                    {
                        try
                        {
                            long ownerUid = pl.Uid > 0 ? pl.Uid : (pl.Owner?.Uid ?? 0);
                            string? albumId = track.Albums?.FirstOrDefault()?.Id.ToString();
                            bool ok = await musicService.AddTrackToPlaylistAsync(ownerUid, pl.Kind, track.Id, albumId, session);
                            if (session.IsCancellationRequested) return;
                            if (ok)
                            {
                                string tpl = GetLoc("TrackToast_AddedToPlaylist", isEn ? "Added to \"{0}\"" : "Добавлено в плейлист «{0}»");
                                playerVm.ShowToast(string.Format(tpl, pl.Title));
                            }
                            else
                            {
                                playerVm.ShowToast(GetLoc("TrackToast_AddToPlaylistFailed", isEn ? "Failed to add to playlist" : "Не удалось добавить в плейлист"));
                            }
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[TrackMenu AddToPlaylist Error] {ex.Message}");
                        }
                    };
                    addToPlaylistItem.Items.Add(plItem);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PopulatePlaylists Error] {ex.Message}");
                addToPlaylistItem.Items.Clear();
                addToPlaylistItem.Items.Add(new MenuFlyoutItem
                {
                    Text = GetLoc("TrackMenu_FailedPlaylists", isEn ? "Failed to load playlists" : "Ошибка загрузки плейлистов"),
                    IsEnabled = false
                });
            }
        };
        flyout.Items.Add(addToPlaylistItem);

        // 6b. Remove from current playlist (if viewing an owned playlist)
        try
        {
            var playlistsVm = App.GetService<PlaylistsViewModel>();
            if (playlistsVm?.IsSelectedPlaylistOwned == true && playlistsVm.SelectedPlaylistTracks.Contains(track))
            {
                var removeFromPlaylistItem = new MenuFlyoutItem
                {
                    Text = GetLoc("TrackMenu_RemoveFromPlaylist", isEn ? "Remove from this playlist" : "Удалить из этого плейлиста"),
                    Icon = new FontIcon
                    {
                        Glyph = "\uE74D",
                        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 85, 85))
                    }
                };
                removeFromPlaylistItem.Click += async (s, e) =>
                {
                    try
                    {
                        if (!session.IsCancellationRequested)
                            await playlistsVm.RemoveTrackFromCurrentPlaylistAsync(track);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[TrackMenu RemoveFromPlaylist Error] {ex.Message}");
                    }
                };
                flyout.Items.Add(removeFromPlaylistItem);
            }
        }
        catch { }

        // 7. Share
        var shareItem = new MenuFlyoutItem
        {
            Text = GetLoc("TrackMenu_Share", isEn ? "Share" : "Поделиться"),
            Icon = new FontIcon { Glyph = "\uE72D" }
        };
        shareItem.Click += (s, e) =>
        {
            string url = (track.Albums != null && track.Albums.Count > 0 && track.Albums[0].Id > 0)
                ? $"https://music.yandex.ru/album/{track.Albums[0].Id}/track/{track.Id}"
                : $"https://music.yandex.ru/track/{track.Id}";

            try
            {
                var dp = new DataPackage();
                dp.SetText(url);
                Clipboard.SetContent(dp);
                playerVm.ShowToast(GetLoc("TrackToast_LinkCopied", isEn ? "Track link copied to clipboard" : "Ссылка на трек скопирована"));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Share Error] {ex.Message}");
            }
        };
        flyout.Items.Add(shareItem);

        // 8. Download to File
        var downloadItem = new MenuFlyoutItem
        {
            Text = GetLoc("TrackMenu_DownloadFile", isEn ? "Download to file" : "Скачать в файл"),
            Icon = new FontIcon { Glyph = "\uE896" }
        };
        downloadItem.Click += async (s, e) =>
        {
            playerVm.ShowToast(GetLoc("TrackToast_Downloading", isEn ? "Downloading track..." : "Скачивание трека началось..."));
            try
            {
                string? cleanName = await DownloadTrackToFileAsync(musicService, track).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(cleanName))
                {
                    playerVm.ShowToast(GetLoc("TrackToast_DownloadFailed", isEn ? "Failed to get download URL" : "Не удалось получить ссылку на трек"));
                    return;
                }

                string downloadTemplate = GetLoc("TrackToast_Downloaded", isEn ? "Downloaded to Downloads: {0}" : "Сохранено в Загрузки: {0}");
                playerVm.ShowToast(string.Format(downloadTemplate, cleanName));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Download Error] {ex.Message}");
                playerVm.ShowToast(GetLoc("TrackToast_DownloadError", isEn ? "Error downloading track" : "Ошибка при скачивании трека"));
            }
        };
        flyout.Items.Add(downloadItem);

        // 9. Track Details
        var detailsItem = new MenuFlyoutItem
        {
            Text = GetLoc("TrackMenu_Details", isEn ? "Track details" : "Информация о треке"),
            Icon = new FontIcon { Glyph = "\uE946" }
        };
        detailsItem.Click += async (s, e) => await ShowTrackDetailsDialogAsync(track);
        flyout.Items.Add(detailsItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 10. FckCensor Options
        bool hasLocalOverride = fckService.HasLocalOverride(track.Id);

        if (!track.Available && !isReplaced)
        {
            var restoreTrackItem = new MenuFlyoutItem
            {
                Text = GetLoc("Fck_RestoreTrack", isEn ? "Restore via FckCensor..." : "Восстановить через FckCensor..."),
                Icon = new FontIcon
                {
                    Glyph = "\uE777",
                    Foreground = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
                }
            };
            restoreTrackItem.Click += async (s, e) =>
            {
                try
                {
                    await ShowReplaceTrackDialogAsync(track, fckService, playerVm);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[TrackMenu RestoreTrack Error] {ex.Message}");
                }
            };
            flyout.Items.Add(restoreTrackItem);

            if (hasLocalOverride)
            {
                var removeLocalOnlyItem = new MenuFlyoutItem
                {
                    Text = GetLoc("Fck_RemoveReplacement", isEn ? "Remove replacement (FckCensor)" : "Удалить замену (FckCensor)"),
                    Icon = new FontIcon { Glyph = "\uE74D", Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 85, 85)) }
                };
                removeLocalOnlyItem.Click += async (s, e) =>
                {
                    try
                    {
                        bool ok = await fckService.RemoveReplacementAsync(track.Id);
                        if (ok)
                        {
                            track.RefreshReplacedStatus();
                            playerVm.ShowToast(GetLoc("Fck_Toast_Restored", isEn ? "Track restored to original" : "Трек восстановлен к оригиналу"));
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[TrackMenu RemoveReplacement Error] {ex.Message}");
                    }
                };
                flyout.Items.Add(removeLocalOnlyItem);
            }

            if (!fckService.IsReported(track.Id))
            {
                var reportUnavailableItem = new MenuFlyoutItem
                {
                    Text = GetLoc("Fck_ReportCensorship", isEn ? "Report censorship" : "Сообщить о цензуре"),
                    Icon = new FontIcon { Glyph = "\uE7BA", Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 185, 0)) }
                };
                reportUnavailableItem.Click += async (s, e) =>
                {
                    try
                    {
                        bool ok = await fckService.ReportCensorshipAsync(track.Id, replaced: false);
                        if (ok)
                        {
                            playerVm.ShowToast(GetLoc("Fck_Toast_Reported", isEn ? "Thank you! Track will be added soon." : "Спасибо! Трек скоро будет добавлен в базу."));
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[TrackMenu ReportCensorship Error] {ex.Message}");
                    }
                };
                flyout.Items.Add(reportUnavailableItem);
            }
        }
        else if (isReplaced || hasLocalOverride)
        {
            var editReplacementItem = new MenuFlyoutItem
            {
                Text = GetLoc("Fck_EditReplacement", isEn ? "Edit replacement (FckCensor)..." : "Редактировать подмену (FckCensor)..."),
                Icon = new FontIcon { Glyph = "\uE70F" }
            };
            editReplacementItem.Click += async (s, e) =>
            {
                try
                {
                    await ShowReplaceTrackDialogAsync(track, fckService, playerVm);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[TrackMenu EditReplacement Error] {ex.Message}");
                }
            };
            flyout.Items.Add(editReplacementItem);

            var removeReplacementItem = new MenuFlyoutItem
            {
                Text = GetLoc("Fck_RemoveReplacement", isEn ? "Remove replacement (FckCensor)" : "Удалить замену (FckCensor)"),
                Icon = new FontIcon { Glyph = "\uE74D", Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 85, 85)) }
            };
            removeReplacementItem.Click += async (s, e) =>
            {
                try
                {
                    bool ok = await fckService.RemoveReplacementAsync(track.Id);
                    if (ok)
                    {
                        track.RefreshReplacedStatus();
                        playerVm.ShowToast(GetLoc("Fck_Toast_Restored", isEn ? "Track restored to original" : "Трек восстановлен к оригиналу"));
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[TrackMenu RemoveReplacement Error] {ex.Message}");
                }
            };
            flyout.Items.Add(removeReplacementItem);
        }
        else
        {
            var replaceTrackItem = new MenuFlyoutItem
            {
                Text = GetLoc("Fck_ReplaceTrack", isEn ? "Replace track (FckCensor)..." : "Подменить трек (FckCensor)..."),
                Icon = new FontIcon { Glyph = "\uE70F" }
            };
            replaceTrackItem.Click += async (s, e) =>
            {
                try
                {
                    await ShowReplaceTrackDialogAsync(track, fckService, playerVm);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[TrackMenu ReplaceTrack Error] {ex.Message}");
                }
            };
            flyout.Items.Add(replaceTrackItem);

            if (!fckService.IsReported(track.Id))
            {
                var reportItem = new MenuFlyoutItem
                {
                    Text = GetLoc("Fck_ReportCensorship", isEn ? "Report censorship" : "Сообщить о цензуре"),
                    Icon = new FontIcon { Glyph = "\uE7BA", Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 185, 0)) }
                };
                reportItem.Click += async (s, e) =>
                {
                    try
                    {
                        bool ok = await fckService.ReportCensorshipAsync(track.Id, replaced: false);
                        if (ok)
                        {
                            playerVm.ShowToast(GetLoc("Fck_Toast_Reported", isEn ? "Thank you! Track will be added soon." : "Спасибо! Трек скоро будет добавлен в базу."));
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[TrackMenu ReportCensorship Error] {ex.Message}");
                    }
                };
                flyout.Items.Add(reportItem);
            }
        }

        return flyout;
    }

    public static async Task ShowTrackDetailsDialogAsync(Track track, string? audioQualityInfo = null)
    {
        var xamlRoot = App.MainWindow?.Content?.XamlRoot;
        if (xamlRoot == null) return;

        var loc = App.Loc;
        bool isEn = loc?.CurrentLanguage == "en";

        string GetLoc(string key, string fallback) =>
            loc != null && loc.GetString(key) is string v && v != key ? v : fallback;

        string albumInfo = track.Albums != null && track.Albums.Count > 0
            ? $"{track.Albums[0].Title}{(track.Albums[0].Year.HasValue ? $" ({track.Albums[0].Year})" : "")}"
            : "—";

        var stack = new StackPanel { Spacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        void AddDetailRow(string label, string value)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var lbl = new TextBlock
            {
                Text = label,
                FontSize = 13,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            };
            var val = new TextBlock
            {
                Text = value,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(val, 1);
            row.Children.Add(lbl);
            row.Children.Add(val);
            stack.Children.Add(row);
        }

        AddDetailRow(GetLoc("TrackDetails_TrackTitle", isEn ? "Title:" : "Название:"), track.FullTitle);
        AddDetailRow(GetLoc("TrackDetails_Artist", isEn ? "Artist:" : "Исполнитель:"), track.ArtistNames);
        AddDetailRow(GetLoc("TrackDetails_Album", isEn ? "Album:" : "Альбом:"), albumInfo);
        var primaryAlbum = track.Albums?.FirstOrDefault();
        if (primaryAlbum != null && !string.IsNullOrWhiteSpace(primaryAlbum.DisplayReleaseDateOrYear))
        {
            AddDetailRow(GetLoc("TrackDetails_ReleaseDate", isEn ? "Release Date:" : "Дата выхода:"), primaryAlbum.DisplayReleaseDateOrYear);
        }
        AddDetailRow(GetLoc("TrackDetails_Duration", isEn ? "Duration:" : "Длительность:"), track.FormattedDuration);
        if (!string.IsNullOrWhiteSpace(audioQualityInfo))
        {
            AddDetailRow(GetLoc("TrackDetails_Quality", isEn ? "Audio Stream:" : "Качество аудио:"), audioQualityInfo);
        }
        AddDetailRow(GetLoc("TrackDetails_TrackId", isEn ? "Track ID:" : "ID трека:"), track.Id);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = GetLoc("TrackDetails_Title", isEn ? "Track Details" : "Информация о треке"),
            Content = stack,
            CloseButtonText = GetLoc("TrackDetails_Close", isEn ? "Close" : "Закрыть"),
            DefaultButton = ContentDialogButton.Close
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch { }
    }

    public static async Task<bool> ShowReplaceTrackDialogAsync(
        Track track,
        IFckCensorService? fckService = null,
        PlayerBarViewModel? playerVm = null)
    {
        var xamlRoot = App.MainWindow?.Content?.XamlRoot;
        if (xamlRoot == null) return false;

        fckService ??= App.GetService<IFckCensorService>();
        playerVm ??= App.GetService<PlayerBarViewModel>();
        var loc = App.Loc;
        bool isEn = loc?.CurrentLanguage == "en";

        string GetLoc(string key, string fallback) =>
            loc?[key] is { } v && !string.IsNullOrEmpty(v) && v != key ? v : fallback;

        var existingLocalSpoof = fckService.GetLocalTrackSpoof(track.Id);
        string? existingAudioPath = fckService.GetLocalTrackFilePath(track.Id);
        bool isReplaced = track.IsReplaced || fckService.IsReplaced(track.Id);

        string initialTitle = existingLocalSpoof?.Title ?? track.Title ?? string.Empty;
        string initialVersion = existingLocalSpoof?.Version ?? track.Version ?? string.Empty;
        string initialArtists = (existingLocalSpoof?.Artists is { Count: > 0 })
            ? string.Join(", ", existingLocalSpoof.Artists.Select(a => a.Name))
            : (track.Artists.Count > 0 ? track.ArtistNames : string.Empty);
        string initialCover = existingLocalSpoof?.CoverUri ?? string.Empty;

        string? selectedAudioPath = null;

        var rootStack = new StackPanel
        {
            Spacing = 12,
            MinWidth = 420
        };

        // Hint for unavailable tracks
        if (!track.Available && !isReplaced)
        {
            var hintBorder = new Border
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1)
            };
            var hintRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            hintRow.Children.Add(new FontIcon
            {
                Glyph = "\uE946",
                FontSize = 14,
                Foreground = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
                VerticalAlignment = VerticalAlignment.Center
            });
            hintRow.Children.Add(new TextBlock
            {
                Text = GetLoc("Fck_Dialog_UnavailableHint", isEn
                    ? "Select a local audio file to restore playback of this unavailable track."
                    : "Выберите локальный аудиофайл, чтобы восстановить воспроизведение трека."),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                MaxWidth = 360
            });
            hintBorder.Child = hintRow;
            rootStack.Children.Add(hintBorder);
        }

        // 1. Audio file (optional)
        var audioSection = new StackPanel { Spacing = 6 };
        audioSection.Children.Add(new TextBlock
        {
            Text = GetLoc("Fck_Dialog_AudioLabel", isEn ? "Audio file (optional)" : "Аудиофайл (необязательно)"),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        });

        var audioGrid = new Grid { ColumnSpacing = 8 };
        audioGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        audioGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var audioBox = new TextBox
        {
            IsReadOnly = true,
            CornerRadius = new CornerRadius(8),
            Text = !string.IsNullOrEmpty(existingAudioPath) ? Path.GetFileName(existingAudioPath) : string.Empty,
            PlaceholderText = GetLoc("Fck_Dialog_AudioPlaceholder", isEn ? "Keep current audio stream" : "Оставить текущий аудиопоток")
        };

        var pickAudioBtn = new Button
        {
            Content = GetLoc("Fck_Dialog_Browse", isEn ? "Browse..." : "Выбрать..."),
            CornerRadius = new CornerRadius(8),
            Height = 32
        };

        Grid.SetColumn(audioBox, 0);
        Grid.SetColumn(pickAudioBtn, 1);
        audioGrid.Children.Add(audioBox);
        audioGrid.Children.Add(pickAudioBtn);
        audioSection.Children.Add(audioGrid);
        rootStack.Children.Add(audioSection);

        // 2. Title & Version
        var titleBox = new TextBox
        {
            Header = GetLoc("Fck_Dialog_TitleLabel", isEn ? "Track title" : "Название трека"),
            Text = initialTitle,
            PlaceholderText = GetLoc("Fck_Dialog_TitlePlaceholder", isEn ? "Enter track title" : "Введите название"),
            CornerRadius = new CornerRadius(8)
        };
        rootStack.Children.Add(titleBox);

        var versionBox = new TextBox
        {
            Header = GetLoc("Fck_Dialog_VersionLabel", isEn ? "Version (optional)" : "Версия (необязательно)"),
            Text = initialVersion,
            PlaceholderText = GetLoc("Fck_Dialog_VersionPlaceholder", isEn ? "e.g. Explicit, Remix, Live" : "Например: Explicit, Remix, Live"),
            CornerRadius = new CornerRadius(8)
        };
        rootStack.Children.Add(versionBox);

        // 3. Artists
        var artistsBox = new TextBox
        {
            Header = GetLoc("Fck_Dialog_ArtistsLabel", isEn ? "Artists (comma-separated)" : "Исполнители (через запятую)"),
            Text = initialArtists,
            PlaceholderText = GetLoc("Fck_Dialog_ArtistsPlaceholder", isEn ? "Artist 1, Artist 2" : "Исполнитель 1, Исполнитель 2"),
            CornerRadius = new CornerRadius(8)
        };
        rootStack.Children.Add(artistsBox);

        // 4. Cover (URL or local file + live preview)
        var coverSection = new StackPanel { Spacing = 6 };
        coverSection.Children.Add(new TextBlock
        {
            Text = GetLoc("Fck_Dialog_CoverLabel", isEn ? "Cover (URL or local file)" : "Обложка (URL или локальный файл)"),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        });

        var coverGrid = new Grid { ColumnSpacing = 8 };
        coverGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        coverGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        coverGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var coverPreviewImg = new Image { Stretch = Stretch.UniformToFill };
        var coverPreviewBorder = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1)
        };
        var coverPreviewHost = new Grid();
        coverPreviewHost.Children.Add(new FontIcon
        {
            Glyph = "\uE8D6",
            FontSize = 16,
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        coverPreviewHost.Children.Add(coverPreviewImg);
        coverPreviewBorder.Child = coverPreviewHost;

        void UpdateCoverPreview(string? candidate)
        {
            try
            {
                string? source = !string.IsNullOrWhiteSpace(candidate) ? candidate.Trim() : track.ThumbnailUrl;
                if (string.IsNullOrWhiteSpace(source))
                {
                    coverPreviewImg.Source = null;
                    return;
                }
                Uri? uri = null;
                if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    source.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    Uri.TryCreate(source.Replace("%%", "100x100"), UriKind.Absolute, out uri);
                }
                else if (Path.IsPathRooted(source) && File.Exists(source))
                {
                    uri = new Uri(source);
                }

                if (uri != null)
                {
                    coverPreviewImg.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(uri)
                    {
                        DecodePixelWidth = 64,
                        DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Logical
                    };
                }
                else
                {
                    coverPreviewImg.Source = null;
                }
            }
            catch
            {
                coverPreviewImg.Source = null;
            }
        }

        var coverBox = new TextBox
        {
            Text = initialCover,
            PlaceholderText = GetLoc("Fck_Dialog_CoverPlaceholder", isEn ? "https://... or pick an image" : "https://... или выберите файл"),
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center
        };

        var pickCoverBtn = new Button
        {
            Content = GetLoc("Fck_Dialog_PickImage", isEn ? "Image..." : "Файл..."),
            CornerRadius = new CornerRadius(8),
            Height = 32,
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(coverPreviewBorder, 0);
        Grid.SetColumn(coverBox, 1);
        Grid.SetColumn(pickCoverBtn, 2);
        coverGrid.Children.Add(coverPreviewBorder);
        coverGrid.Children.Add(coverBox);
        coverGrid.Children.Add(pickCoverBtn);
        coverSection.Children.Add(coverGrid);
        rootStack.Children.Add(coverSection);

        UpdateCoverPreview(initialCover);

        string dialogTitle = (!track.Available && !isReplaced)
            ? GetLoc("Fck_Dialog_RestoreTitle", isEn ? "Restore Track via FckCensor" : "Восстановить трек (FckCensor)")
            : GetLoc("Fck_Dialog_Title", isEn ? "Replace Track & Metadata (FckCensor)" : "Подмена трека и метаданных (FckCensor)");

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = dialogTitle,
            Content = new ScrollViewer
            {
                Content = rootStack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            },
            PrimaryButtonText = GetLoc("Fck_Dialog_Save", isEn ? "Save" : "Сохранить"),
            CloseButtonText = GetLoc("Fck_Dialog_Cancel", isEn ? "Cancel" : "Отмена"),
            DefaultButton = ContentDialogButton.Primary,
            PrimaryButtonStyle = Application.Current.Resources.TryGetValue("AccentButtonStyle", out var styleObj) ? styleObj as Style : null
        };

        void UpdateSaveEnabled()
        {
            bool metadataChanged =
                !string.Equals(titleBox.Text.Trim(), initialTitle.Trim(), StringComparison.Ordinal) ||
                !string.Equals(versionBox.Text.Trim(), initialVersion.Trim(), StringComparison.Ordinal) ||
                !string.Equals(artistsBox.Text.Trim(), initialArtists.Trim(), StringComparison.Ordinal) ||
                !string.Equals(coverBox.Text.Trim(), initialCover.Trim(), StringComparison.Ordinal);

            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(selectedAudioPath) || metadataChanged;
        }

        titleBox.TextChanged += (_, _) => UpdateSaveEnabled();
        versionBox.TextChanged += (_, _) => UpdateSaveEnabled();
        artistsBox.TextChanged += (_, _) => UpdateSaveEnabled();
        coverBox.TextChanged += (_, _) =>
        {
            UpdateCoverPreview(coverBox.Text);
            UpdateSaveEnabled();
        };

        pickAudioBtn.Click += async (_, _) =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary
                };
                picker.FileTypeFilter.Add(".mp3");
                picker.FileTypeFilter.Add(".wav");
                picker.FileTypeFilter.Add(".flac");
                picker.FileTypeFilter.Add(".ogg");
                picker.FileTypeFilter.Add(".m4a");
                picker.FileTypeFilter.Add(".aac");

                if (App.MainWindow != null)
                {
                    IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                }

                var file = await picker.PickSingleFileAsync();
                if (file != null)
                {
                    selectedAudioPath = file.Path;
                    audioBox.Text = file.Name;
                    UpdateSaveEnabled();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FckDialog PickAudio Error] {ex.Message}");
            }
        };

        pickCoverBtn.Click += async (_, _) =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".webp");

                if (App.MainWindow != null)
                {
                    IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                }

                var file = await picker.PickSingleFileAsync();
                if (file != null)
                {
                    coverBox.Text = file.Path;
                    UpdateCoverPreview(file.Path);
                    UpdateSaveEnabled();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FckDialog PickCover Error] {ex.Message}");
            }
        };

        UpdateSaveEnabled();

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[FckDialog ShowAsync Error] {ex.Message}");
            return false;
        }

        if (result != ContentDialogResult.Primary)
        {
            return false;
        }

        string newTitle = titleBox.Text.Trim();
        string newVersion = versionBox.Text.Trim();
        string newArtistsRaw = artistsBox.Text.Trim();
        string newCover = coverBox.Text.Trim();

        bool anyMetaModified =
            !string.Equals(newTitle, initialTitle.Trim(), StringComparison.Ordinal) ||
            !string.Equals(newVersion, initialVersion.Trim(), StringComparison.Ordinal) ||
            !string.Equals(newArtistsRaw, initialArtists.Trim(), StringComparison.Ordinal) ||
            !string.Equals(newCover, initialCover.Trim(), StringComparison.Ordinal) ||
            existingLocalSpoof != null;

        TrackSpoof? spoofToSave = null;
        if (anyMetaModified)
        {
            var parsedArtists = newArtistsRaw
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(name => new Artist { Name = name })
                .ToList();

            spoofToSave = new TrackSpoof
            {
                Title = !string.IsNullOrWhiteSpace(newTitle) ? newTitle : null,
                Version = !string.IsNullOrWhiteSpace(newVersion) ? newVersion : null,
                Artists = parsedArtists.Count > 0 ? parsedArtists : null,
                CoverUri = !string.IsNullOrWhiteSpace(newCover) ? newCover : null,
                DurationMs = existingLocalSpoof?.DurationMs,
                AlbumIds = existingLocalSpoof?.AlbumIds,
                Albums = existingLocalSpoof?.Albums,
                IsVirtual = existingLocalSpoof?.IsVirtual ?? false
            };
        }

        bool saved = await fckService.ReplaceTrackAsync(track.Id, selectedAudioPath, spoofToSave);
        if (saved)
        {
            track.RefreshReplacedStatus();
            playerVm.ShowToast(!string.IsNullOrEmpty(selectedAudioPath)
                ? GetLoc("Fck_Toast_Replaced", isEn ? "Track replaced (FckCensor)" : "Трек успешно подменён (FckCensor)")
                : GetLoc("Fck_Toast_MetadataSaved", isEn ? "Track metadata saved (FckCensor)" : "Метаданные трека сохранены (FckCensor)"));
            return true;
        }

        playerVm.ShowToast(GetLoc("Fck_Toast_SaveFailed", isEn ? "Failed to save track replacement" : "Не удалось сохранить подмену трека"));
        return false;
    }

    private static bool IsReservedDeviceName(string name)
    {
        var baseName = name.Split('.')[0].ToUpperInvariant();
        return baseName is "CON" or "PRN" or "AUX" or "NUL"
            or "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or "COM6" or "COM7" or "COM8" or "COM9"
            or "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9";
    }

    internal static async Task<string?> DownloadTrackToFileAsync(IYandexMusicService musicService, Track track)
    {
        var (streamUrl, quality) = await musicService.GetTrackStreamInfoAsync(track.Id).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            streamUrl = await musicService.GetTrackDownloadUrlAsync(track.Id).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            return null;
        }

        string downloadsFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string destDir = Path.Combine(downloadsFolder, "Downloads");
        if (!Directory.Exists(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        string rawBase = $"{track.ArtistNames} - {track.FullTitle}";
        string cleanBase = string.Join("_", rawBase.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.', ' ');
        if (cleanBase.Length > 120) cleanBase = cleanBase[..120].TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(cleanBase) || IsReservedDeviceName(cleanBase)) cleanBase = $"Track_{track.Id}";

        string tempPath = Path.Combine(destDir, $".ym_dl_{Guid.NewGuid():N}.part");
        try
        {
            using var httpClient = YandexBypassProxy.CreateHttpClient(TimeSpan.FromMinutes(5));
            var (ok, ext) = await TryDownloadAndMaybeDecryptAsync(httpClient, streamUrl, quality, tempPath).ConfigureAwait(false);

            if (!ok && (quality?.IsEncrypted == true || quality?.IsLossless == true))
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                var (hqUrl, hqQuality) = await musicService.GetTrackStreamInfoAsync(track.Id, AudioQualityPreference.HighestBitrate).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(hqUrl))
                {
                    quality = hqQuality;
                    (ok, ext) = await TryDownloadAndMaybeDecryptAsync(httpClient, hqUrl, hqQuality, tempPath).ConfigureAwait(false);
                }
            }

            if (!ok || string.IsNullOrEmpty(ext))
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return null;
            }

            string cleanName = $"{cleanBase}{ext}";
            string destPath = Path.Combine(destDir, cleanName);
            File.Move(tempPath, destPath, overwrite: true);
            return cleanName;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static async Task<(bool Ok, string? Extension)> TryDownloadAndMaybeDecryptAsync(
        HttpClient httpClient,
        string streamUrl,
        StreamAudioQuality? quality,
        string tempPath)
    {
        bool isEncrypted = quality?.IsEncrypted == true;
        byte[]? aesKey = null;
        if (isEncrypted && !StreamDecryptor.TryParseKey(quality!.Key, out aesKey))
        {
            return (false, null);
        }

        using var response = await httpClient.GetAsync(streamUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return (false, null);
        }

        await using (var remoteStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
        await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            if (isEncrypted && aesKey != null)
            {
                await StreamDecryptor.DecryptStreamAsync(remoteStream, fileStream, aesKey).ConfigureAwait(false);
            }
            else
            {
                await remoteStream.CopyToAsync(fileStream, 81920).ConfigureAwait(false);
            }
            await fileStream.FlushAsync().ConfigureAwait(false);
        }

        byte[] header = new byte[16];
        int headerRead;
        await using (var verifyStream = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            headerRead = await verifyStream.ReadAsync(header.AsMemory(0, header.Length)).ConfigureAwait(false);
        }

        if (isEncrypted && !StreamDecryptor.HasValidAudioHeader(header.AsSpan(0, headerRead), quality?.Codec))
        {
            return (false, null);
        }

        string ext = StreamDecryptor.ResolveFileExtension(quality?.Codec, header.AsSpan(0, headerRead));
        return (true, ext);
    }
}
