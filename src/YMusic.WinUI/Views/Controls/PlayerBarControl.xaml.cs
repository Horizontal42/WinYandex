#nullable enable

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using YMusic.WinUI.ViewModels;

namespace YMusic.WinUI.Views.Controls;

public sealed partial class PlayerBarControl : UserControl
{
    private void Like_Click(object sender, RoutedEventArgs e) => Helpers.PlayerAnimations.PulseLike(sender);

    public PlayerBarViewModel ViewModel { get; }

    private static readonly Windows.UI.ViewManagement.UISettings UiSettings = new();

    private void OnCoverOpened(object sender, RoutedEventArgs args)
    {
        if (sender is not Image image || !UiSettings.AnimationsEnabled) return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(image);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f);
        fade.Duration = System.TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Opacity", fade);
    }

    public PlayerBarControl()
    {
        ViewModel = App.GetService<PlayerBarViewModel>();
        InitializeComponent();
        Bindings.Update();

        SeekSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SeekSlider_PointerPressed), true);
        SeekSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(SeekSlider_PointerReleased), true);
        SeekSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(SeekSlider_PointerCaptureLost), true);

        VolumeContainer.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(VolumeContainer_PointerWheelChanged), true);
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        Bindings.Update();
        UpdateResponsiveLayout(RootPlayerBarGrid.ActualWidth);
    }

    private void RootPlayerBarGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
    }

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0) return;
        bool narrow = width < 1000;
        PlayerExtras.Spacing = width < 860 ? 4 : 8;
        VolumeSlider.Visibility = width < 800 ? Visibility.Collapsed : Visibility.Visible;
        double leftWidth = width < 720 ? 176 : narrow ? 220 : 320;
        if (Math.Abs(LeftTrackColumn.Width.Value - leftWidth) > 0.5)
        {
            LeftTrackColumn.Width = new GridLength(leftWidth);
        }
        double volMaxWidth = narrow ? 64 : 180;
        if (Math.Abs(VolumeSlider.MaxWidth - volMaxWidth) > 0.5)
        {
            VolumeSlider.MaxWidth = volMaxWidth;
        }
    }

    private void VolumeContainer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(null).Properties.MouseWheelDelta;
        if (delta != 0)
        {
            double step = delta > 0 ? 2.0 : -2.0;
            ViewModel.ChangeVolume(step);
            e.Handled = true;
        }
    }

    private void VolumePercentageBadge_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (VolumePercentageBox != null && VolumePercentageBadge != null)
        {
            VolumePercentageBadge.Visibility = Visibility.Collapsed;
            VolumePercentageBox.Visibility = Visibility.Visible;
            VolumePercentageBox.Text = Math.Round(ViewModel.Volume).ToString();
            VolumePercentageBox.Focus(FocusState.Programmatic);
            VolumePercentageBox.SelectAll();
            e.Handled = true;
        }
    }

    private void VolumePercentageBox_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitVolumeText();
    }

    private void VolumePercentageBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            CommitVolumeText();
            VolumeSlider.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            if (VolumePercentageBox != null && VolumePercentageBadge != null)
            {
                VolumePercentageBox.Visibility = Visibility.Collapsed;
                VolumePercentageBadge.Visibility = Visibility.Visible;
            }
            VolumeSlider.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private void CommitVolumeText()
    {
        if (VolumePercentageBox == null || VolumePercentageBadge == null) return;
        if (VolumePercentageBox.Visibility != Visibility.Visible) return;
        VolumePercentageBox.Visibility = Visibility.Collapsed;
        VolumePercentageBadge.Visibility = Visibility.Visible;
        ViewModel.SetVolumeFromInput(VolumePercentageBox.Text);
    }

    private void SeekSlider_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Leave modified shortcuts (such as Ctrl+Right for the next track) to the shell.
        if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ||
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;

        if (SeekSlider.Maximum <= 0) return;

        double target;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Left:
            case Windows.System.VirtualKey.Down:
                target = SeekSlider.Value - 5;
                break;
            case Windows.System.VirtualKey.Right:
            case Windows.System.VirtualKey.Up:
                target = SeekSlider.Value + 5;
                break;
            case Windows.System.VirtualKey.PageDown:
                target = SeekSlider.Value - 10;
                break;
            case Windows.System.VirtualKey.PageUp:
                target = SeekSlider.Value + 10;
                break;
            case Windows.System.VirtualKey.Home:
                target = 0;
                break;
            case Windows.System.VirtualKey.End:
                target = SeekSlider.Maximum;
                break;
            default:
                return;
        }

        ViewModel.StartSeeking();
        ViewModel.FinishSeeking(Math.Clamp(target, 0, SeekSlider.Maximum));
        e.Handled = true;
    }

    private void SeekSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        ViewModel.StartSeeking();
    }

    private void SeekSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Slider slider)
        {
            ViewModel.FinishSeeking(slider.Value);
        }
    }

    private void SeekSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Slider slider)
        {
            ViewModel.FinishSeeking(slider.Value);
        }
    }

    private void CoverButton_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (CoverHoverOverlay != null)
        {
            CoverHoverOverlay.Opacity = 1;
        }
    }

    private void CoverButton_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (CoverHoverOverlay != null)
        {
            CoverHoverOverlay.Opacity = 0;
        }
    }

    private async void TrackOptionsFlyout_Opening(object? sender, object e)
    {
        try
        {
            await ViewModel.PopulatePlaylistSubItemAsync(AddToPlaylistSubItem);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PlayerBarControl] TrackOptionsFlyout_Opening error: {ex.Message}");
        }
    }
}

