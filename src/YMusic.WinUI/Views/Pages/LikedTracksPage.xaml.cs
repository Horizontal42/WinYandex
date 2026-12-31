#nullable enable

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using YMusic.WinUI.Models;
using YMusic.WinUI.ViewModels;

namespace YMusic.WinUI.Views.Pages;

public sealed partial class LikedTracksPage : Page
{
    public LikedTracksViewModel ViewModel { get; }
    private ScrollViewer? _listScrollViewer;

    public LikedTracksPage()
    {
        ViewModel = App.GetService<LikedTracksViewModel>();
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.FilterApplied -= OnFilterApplied;
        ViewModel.FilterApplied += OnFilterApplied;

        if (!ViewModel.HasLoaded && !ViewModel.IsBusy)
        {
            await ViewModel.LoadTracksAsync();
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.FilterApplied -= OnFilterApplied;
    }

    private void OnFilterApplied(object? sender, EventArgs e)
    {
        _listScrollViewer ??= FindChildScrollViewer(TracksListView);
        _listScrollViewer?.ChangeView(null, 0, null, true);
    }

    private static ScrollViewer? FindChildScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var nested = FindChildScrollViewer(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private async void TrackListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Track track)
        {
            await ViewModel.PlayTrackCommand.ExecuteAsync(track);
        }
    }

    private async void UnlikeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is Track track)
        {
            await ViewModel.UnlikeTrackCommand.ExecuteAsync(track);
        }
    }

    private void TrackTitle_Click(object sender, RoutedEventArgs e)
    {
        TrackAlbum_Click(sender, e);
    }

    private async void TrackAlbum_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement button && button.Tag is Track track)
        {
            var album = track.Albums?.FirstOrDefault();
            if (album != null && album.Id > 0)
            {
                await App.GetService<YMusic.WinUI.Services.Interfaces.INavigationService>().NavigateToAlbumAsync(album);
            }
            else if (!string.IsNullOrEmpty(track.Id) && track.Id.Contains(':'))
            {
                var parts = track.Id.Split(':');
                if (parts.Length > 1 && long.TryParse(parts[1], out long albumId) && albumId > 0)
                {
                    await App.GetService<YMusic.WinUI.Services.Interfaces.INavigationService>().NavigateToAlbumByIdAsync(albumId, track.AlbumTitle);
                }
            }
        }
    }

    private async void TrackArtist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement anchor && anchor.Tag is Track track)
        {
            await YMusic.WinUI.Helpers.ArtistNavigationHelper.NavigateToTrackArtistAsync(anchor, track);
        }
    }
}
