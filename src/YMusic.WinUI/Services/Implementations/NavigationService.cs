#nullable enable

using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;
using YMusic.WinUI.ViewModels;
using YMusic.WinUI.Views;
using YMusic.WinUI.Views.Pages;

namespace YMusic.WinUI.Services.Implementations;

public sealed class NavigationService : INavigationService
{
    private ShellWindow? _shellWindow;

    private readonly List<NavigationEntry> _backStack = new();
    private readonly List<NavigationEntry> _forwardStack = new();
    private NavigationEntry? _current;
    private bool _restoring;
    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;

    private static void Push(List<NavigationEntry> stack, NavigationEntry entry)
    {
        if (stack.Count == 30) stack.RemoveAt(0);
        stack.Add(entry.Tag == "Search"
            ? entry with { Query = App.GetService<SearchViewModel>().Query }
            : entry);
    }

    public void ResetHistory()
    {
        _current = null;
        _backStack.Clear();
        _forwardStack.Clear();
        _shellWindow?.UpdateHistoryButtons();
    }

    public void Record(NavigationEntry entry)
    {
        if (_restoring) return;
        if (_current?.Tag == entry.Tag && _current.Id == entry.Id && _current.Kind == entry.Kind)
            return;
        if (_current != null) Push(_backStack, _current);
        _forwardStack.Clear();
        _current = entry;
        _shellWindow?.UpdateHistoryButtons();
    }

    public bool GoBack() => Traverse(_backStack, _forwardStack);
    public bool GoForward() => Traverse(_forwardStack, _backStack);

    private bool Traverse(List<NavigationEntry> source, List<NavigationEntry> destination)
    {
        if (_shellWindow == null || _current == null || source.Count == 0) return false;
        Push(destination, _current);
        var target = source[^1];
        source.RemoveAt(source.Count - 1);
        // Commit synchronously. A late detail response must not change the stacks.
        _current = target;
        _shellWindow.UpdateHistoryButtons();
        _shellWindow.ViewModel.PlayerBar.IsNowPlayingDrawerOpen = false;
        // The shell selects a section synchronously, before any network loads.
        _restoring = true;
        try { _ = RestoreAsync(target); }
        finally { _restoring = false; }
        return true;
    }

    private async Task RestoreAsync(NavigationEntry entry)
    {
        try
        {
            switch (entry.Tag)
            {
                case "ExploreAlbum":
                case "ExplorePlaylist":
                    NavigateToTag("Explore");
                    var explore = App.GetService<ExploreViewModel>();
                    if (entry.Tag == "ExploreAlbum")
                        await explore.OpenAlbumAsync(new Album { Id = entry.Id, Title = entry.Title ?? string.Empty });
                    else
                        await explore.OpenPlaylistAsync(new Playlist
                        {
                            Uid = entry.Id, Kind = entry.Kind, Title = entry.Title ?? string.Empty
                        });
                    break;
                case "Artist":
                    await NavigateToArtistByIdAsync(entry.Id, entry.Title);
                    break;
                case "Album":
                    await NavigateToAlbumAsync(new Album { Id = entry.Id, Title = entry.Title ?? string.Empty }, entry.Pinned);
                    break;
                case "Playlist":
                    await NavigateToPlaylistAsync(new Playlist
                    {
                        Uid = entry.Id, Kind = entry.Kind, Title = entry.Title ?? string.Empty
                    }, entry.Pinned);
                    break;
                case "Search":
                    NavigateToTag("Search");
                    App.GetService<SearchViewModel>().SetQueryAndSearch(entry.Query ?? string.Empty);
                    break;
                default:
                    NavigateToTag(entry.Tag);
                    break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Navigation] {ex}");
        }
    }

    public void Initialize(ShellWindow shellWindow)
    {
        _shellWindow = shellWindow;
    }

    public void NavigateToTag(string tag)
    {
        void Execute()
        {
            _shellWindow?.NavigateToTag(tag);
        }

        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(Execute);
        }
        else
        {
            Execute();
        }
    }

    public async Task NavigateToAlbumAsync(Album album, bool isFromPinned = false)
    {
        if (album == null || _shellWindow == null) return;

        var playlistsVm = App.GetService<PlaylistsViewModel>();
        var tcs = new TaskCompletionSource();

        void Execute()
        {
            try
            {
                Record(new NavigationEntry("Album", album.Id, Title: album.Title, Pinned: isFromPinned));
                // If this album is already open and visible on PlaylistsPage, do nothing
                if (playlistsVm.IsDetailOpen && playlistsVm.SelectedAlbum?.Id == album.Id &&
                    _shellWindow.IsPlaylistsPageActive &&
                    _shellWindow.CurrentPlaylistsPage?.IsDetailViewVisible == true)
                {
                    if (isFromPinned)
                    {
                        playlistsVm.IsBackButtonVisible = false;
                    }
                    tcs.TrySetResult();
                    return;
                }
                async System.Threading.Tasks.Task LoadAsync()
                {
                    try
                    {
                        await playlistsVm.OpenAlbumAsync(album);
                        _shellWindow.CurrentPlaylistsPage?.ResetScrollAndHeader();
                        tcs.TrySetResult();
                    }
                    catch (Exception loadEx)
                    {
                        tcs.TrySetException(loadEx);
                    }
                }

                _ = LoadAsync();

                if (isFromPinned)
                {
                    playlistsVm.IsBackButtonVisible = false;
                    playlistsVm.PreviousPageTag = null;
                    _shellWindow.EnsurePlaylistsPageVisible();
                    _shellWindow.SelectPinnedItem($"album:{album.Id}");
                }
                else
                {
                    playlistsVm.IsBackButtonVisible = true;
                    string? currentTag = _shellWindow.CurrentPageTag;
                    if (!string.IsNullOrEmpty(currentTag) && currentTag != "Playlists")
                    {
                        playlistsVm.PreviousPageTag = currentTag;
                    }
                    _shellWindow.ClearNavSelection();
                    _shellWindow.EnsurePlaylistsPageVisible();
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }

        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            if (!dispatcher.TryEnqueue(Execute))
            {
                tcs.TrySetCanceled();
            }
        }
        else
        {
            Execute();
        }

        await tcs.Task;
    }

    public async Task NavigateToAlbumByIdAsync(long albumId, string? albumTitle = null)
    {
        var album = new Album
        {
            Id = albumId,
            Title = albumTitle ?? string.Empty
        };
        await NavigateToAlbumAsync(album);
    }

    public async Task NavigateToPlaylistAsync(Playlist playlist, bool isFromPinned = false)
    {
        if (playlist == null || _shellWindow == null) return;

        var playlistsVm = App.GetService<PlaylistsViewModel>();
        var tcs = new TaskCompletionSource();

        void Execute()
        {
            try
            {
                Record(new NavigationEntry("Playlist", playlist.Uid, playlist.Kind, playlist.Title, Pinned: isFromPinned));
                // If this playlist is already open and visible on PlaylistsPage, do nothing
                if (playlistsVm.IsDetailOpen &&
                    playlistsVm.SelectedPlaylist?.Uid == playlist.Uid &&
                    playlistsVm.SelectedPlaylist?.Kind == playlist.Kind &&
                    playlistsVm.SelectedAlbum == null &&
                    _shellWindow.IsPlaylistsPageActive &&
                    _shellWindow.CurrentPlaylistsPage?.IsDetailViewVisible == true)
                {
                    if (isFromPinned)
                    {
                        playlistsVm.IsBackButtonVisible = false;
                    }
                    tcs.TrySetResult();
                    return;
                }
                async System.Threading.Tasks.Task LoadAsync()
                {
                    try
                    {
                        await playlistsVm.OpenPlaylistAsync(playlist);
                        _shellWindow.CurrentPlaylistsPage?.ResetScrollAndHeader();
                        tcs.TrySetResult();
                    }
                    catch (Exception loadEx)
                    {
                        tcs.TrySetException(loadEx);
                    }
                }

                _ = LoadAsync();

                if (isFromPinned)
                {
                    playlistsVm.IsBackButtonVisible = false;
                    playlistsVm.PreviousPageTag = null;
                    _shellWindow.EnsurePlaylistsPageVisible();
                    _shellWindow.SelectPinnedItem($"playlist:{playlist.Uid}:{playlist.Kind}");
                }
                else
                {
                    playlistsVm.IsBackButtonVisible = true;
                    string? currentTag = _shellWindow.CurrentPageTag;
                    if (!string.IsNullOrEmpty(currentTag) && currentTag != "Playlists")
                    {
                        playlistsVm.PreviousPageTag = currentTag;
                    }
                    _shellWindow.ClearNavSelection();
                    _shellWindow.EnsurePlaylistsPageVisible();
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }

        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            if (!dispatcher.TryEnqueue(Execute))
            {
                tcs.TrySetCanceled();
            }
        }
        else
        {
            Execute();
        }

        await tcs.Task;
    }

    public async Task NavigateToArtistAsync(Artist artist)
    {
        if (artist == null || _shellWindow == null) return;

        var tcs = new TaskCompletionSource();

        void Execute()
        {
            try
            {
                _ = _shellWindow.NavigateToArtistAsync(artist).ContinueWith(t =>
                {
                    if (t.IsFaulted && t.Exception != null) tcs.TrySetException(t.Exception.InnerExceptions);
                    else tcs.TrySetResult();
                });
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }

        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            if (!dispatcher.TryEnqueue(Execute))
            {
                tcs.TrySetCanceled();
            }
        }
        else
        {
            Execute();
        }

        await tcs.Task;
    }

    public async Task NavigateToArtistByIdAsync(long artistId, string? artistName = null)
    {
        if (_shellWindow == null) return;

        var tcs = new TaskCompletionSource();

        void Execute()
        {
            try
            {
                _ = _shellWindow.NavigateToArtistByIdAsync(artistId, artistName).ContinueWith(t =>
                {
                    if (t.IsFaulted && t.Exception != null) tcs.TrySetException(t.Exception.InnerExceptions);
                    else tcs.TrySetResult();
                });
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }

        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            if (!dispatcher.TryEnqueue(Execute))
            {
                tcs.TrySetCanceled();
            }
        }
        else
        {
            Execute();
        }

        await tcs.Task;
    }

    public void NavigateToSearch(string? query = null)
    {
        void Execute()
        {
            if (_shellWindow == null) return;
            _shellWindow.NavigateToTag("Search");
            if (!string.IsNullOrWhiteSpace(query))
            {
                var searchVm = App.GetService<SearchViewModel>();
                searchVm.SetQueryAndSearch(query);
            }
        }

        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(Execute);
        }
        else
        {
            Execute();
        }
    }
}
