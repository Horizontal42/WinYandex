#nullable enable

using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using YMusic.WinUI.Models;
using YMusic.WinUI.ViewModels;

namespace YMusic.WinUI.Views.Pages;

public sealed partial class WavePage : Page
{
    private void Like_Click(object sender, RoutedEventArgs e) => Helpers.PlayerAnimations.PulseLike(sender);

    public WaveViewModel ViewModel { get; }

    public WavePage()
    {
        ViewModel = App.GetService<WaveViewModel>();
        InitializeComponent();
        Loaded += (_, _) => Bindings.Update();
        Unloaded += (_, _) => Bindings.StopTracking();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.SyncPlayerState();
    }

    private void PresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is WavePreset pData)
        {
            _ = ViewModel.StartWaveCommand.ExecuteAsync(pData);
            return;
        }

        if (sender is Button btn && btn.Tag is string tag)
        {
            var preset = ViewModel.Presets.FirstOrDefault(p =>
                string.Equals(p.Id, tag, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.StationTag, tag, StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(tag, "workbackground", StringComparison.OrdinalIgnoreCase) && string.Equals(p.Id, "work", StringComparison.OrdinalIgnoreCase)));
            if (preset != null)
            {
                _ = ViewModel.StartWaveCommand.ExecuteAsync(preset);
                return;
            }
        }
    }

    private void UpcomingTracks_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Track track)
        {
            _ = ViewModel.PlayUpcomingTrackCommand.ExecuteAsync(track);
        }
    }
}
