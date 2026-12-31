#nullable enable

using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using YMusic.WinUI.Models;
using YMusic.WinUI.ViewModels;

namespace YMusic.WinUI.Views.Controls;

public sealed partial class NowPlayingDrawerControl : UserControl
{
    private void Like_Click(object sender, RoutedEventArgs e) => Helpers.PlayerAnimations.PulseLike(sender);

    public PlayerBarViewModel ViewModel => App.GetService<PlayerBarViewModel>();
    public UIElement TitleBarDragRegion => HeaderBarGrid;

    private Storyboard? _currentTransition;
    private Storyboard? _textRefreshStoryboard;
    private bool _isProgrammaticScrolling;
    private DispatcherQueueTimer? _programmaticScrollResetTimer;
    private DispatcherQueueTimer? _smoothCenterTimer;
    private System.ComponentModel.PropertyChangedEventHandler? _vmPropertyChangedHandler;
    private XamlRoot? _subscribedXamlRoot;

    public NowPlayingDrawerControl()
    {
        InitializeComponent();

        if (ViewModel.IsNowPlayingDrawerOpen)
        {
            Visibility = Visibility.Visible;
            IsHitTestVisible = true;
            RootDrawerGrid.Opacity = 1.0;
            DrawerTranslateTransform.Y = 0.0;
            CoverScaleTransform.ScaleX = 1.0;
            CoverScaleTransform.ScaleY = 1.0;
        }
        else
        {
            Visibility = Visibility.Collapsed;
            IsHitTestVisible = false;
            RootDrawerGrid.Opacity = 0.0;
            DrawerTranslateTransform.Y = 50.0;
            CoverScaleTransform.ScaleX = 0.94;
            CoverScaleTransform.ScaleY = 0.94;
        }

        _vmPropertyChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(PlayerBarViewModel.CurrentTrack))
            {
                DispatcherQueue.TryEnqueue(AnimateTrackChange);
            }
            else if (e.PropertyName == nameof(PlayerBarViewModel.ShowSyncLyricsButton))
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (ViewModel.IsNowPlayingDrawerOpen && Visibility == Visibility.Visible)
                    {
                        HeaderBarGrid.UpdateLayout();
                        UpdateDragPassthroughRegions();
                    }
                });
            }
        };

        SeekSlider.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(SeekSlider_PointerPressed), true);
        SeekSlider.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(SeekSlider_PointerReleased), true);
        SeekSlider.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(SeekSlider_PointerCaptureLost), true);

        DrawerVolumeContainer.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(DrawerVolumeContainer_PointerWheelChanged), true);
    }

    private void LyricsTab_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsQueueTab = false;
        ViewModel_ActiveLyricChanged(this, ViewModel.ActiveLyricLine);
        ((Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)sender).IsChecked = true;
    }

    private void QueueTab_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsHistory = false;
        ViewModel.IsQueueTab = true;
        ((Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)sender).IsChecked = true;
    }

    private void HistoryTab_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsHistory = true;
        ViewModel.IsQueueTab = true;
        ((Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)sender).IsChecked = true;
    }

    private async void Queue_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is QueueRow row && row.Entry.Track.Available)
            await ViewModel.PlayRowAsync(row);
    }

    private void RemoveRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: QueueRow row }) ViewModel.RemoveRow(row);
    }

    private void Queue_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (args.Items.FirstOrDefault() is QueueRow row) ViewModel.FinishReorder(row);
    }

    private void DrawerVolumeContainer_PointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(null).Properties.MouseWheelDelta;
        if (delta != 0)
        {
            double step = delta > 0 ? 2.0 : -2.0;
            ViewModel.ChangeVolume(step);
            e.Handled = true;
        }
    }

    private void DrawerVolumePercentageBadge_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (DrawerVolumePercentageBox != null && DrawerVolumePercentageBadge != null)
        {
            DrawerVolumePercentageBadge.Visibility = Visibility.Collapsed;
            DrawerVolumePercentageBox.Visibility = Visibility.Visible;
            DrawerVolumePercentageBox.Text = Math.Round(ViewModel.Volume).ToString();
            DrawerVolumePercentageBox.Focus(FocusState.Programmatic);
            DrawerVolumePercentageBox.SelectAll();
            e.Handled = true;
        }
    }

    private void DrawerVolumePercentageBox_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitDrawerVolumeText();
    }

    private void DrawerVolumePercentageBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            CommitDrawerVolumeText();
            DrawerVolumeSlider.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            if (DrawerVolumePercentageBox != null && DrawerVolumePercentageBadge != null)
            {
                DrawerVolumePercentageBox.Visibility = Visibility.Collapsed;
                DrawerVolumePercentageBadge.Visibility = Visibility.Visible;
            }
            DrawerVolumeSlider.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private void CommitDrawerVolumeText()
    {
        if (DrawerVolumePercentageBox == null || DrawerVolumePercentageBadge == null) return;
        ViewModel.SetVolumeFromInput(DrawerVolumePercentageBox.Text);
        DrawerVolumePercentageBox.Visibility = Visibility.Collapsed;
        DrawerVolumePercentageBadge.Visibility = Visibility.Visible;
    }

    private void SeekSlider_PreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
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

    private void SeekSlider_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        ViewModel.StartSeeking();
    }

    private void SeekSlider_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Slider slider)
        {
            ViewModel.FinishSeeking(slider.Value);
        }
    }

    private void SeekSlider_PointerCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Slider slider)
        {
            ViewModel.FinishSeeking(slider.Value);
        }
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        if (_vmPropertyChangedHandler != null)
        {
            ViewModel.PropertyChanged -= _vmPropertyChangedHandler;
            ViewModel.PropertyChanged += _vmPropertyChangedHandler;
        }
        ViewModel.ActiveLyricChanged -= ViewModel_ActiveLyricChanged;
        ViewModel.ActiveLyricChanged += ViewModel_ActiveLyricChanged;
        LyricsListView.VerticalOffsetChanged -= LyricsListView_VerticalOffsetChanged;
        LyricsListView.VerticalOffsetChanged += LyricsListView_VerticalOffsetChanged;

        SizeChanged -= NowPlayingDrawerControl_SizeChanged;
        SizeChanged += NowPlayingDrawerControl_SizeChanged;
        HeaderBarGrid.SizeChanged -= HeaderLayout_SizeChanged;
        HeaderBarGrid.SizeChanged += HeaderLayout_SizeChanged;
        HeaderCenterSyncPanel.SizeChanged -= HeaderLayout_SizeChanged;
        HeaderCenterSyncPanel.SizeChanged += HeaderLayout_SizeChanged;

        if (_subscribedXamlRoot != XamlRoot)
        {
            if (_subscribedXamlRoot != null)
            {
                _subscribedXamlRoot.Changed -= XamlRoot_Changed;
            }
            _subscribedXamlRoot = XamlRoot;
            if (_subscribedXamlRoot != null)
            {
                _subscribedXamlRoot.Changed += XamlRoot_Changed;
            }
        }

        if (_programmaticScrollResetTimer == null)
        {
            _programmaticScrollResetTimer = DispatcherQueue.CreateTimer();
            _programmaticScrollResetTimer.Interval = TimeSpan.FromMilliseconds(450);
            _programmaticScrollResetTimer.Tick += (s, args) =>
            {
                _programmaticScrollResetTimer.Stop();
                _isProgrammaticScrolling = false;
            };
        }

        if (_smoothCenterTimer == null)
        {
            _smoothCenterTimer = DispatcherQueue.CreateTimer();
            _smoothCenterTimer.Interval = TimeSpan.FromMilliseconds(80);
            _smoothCenterTimer.Tick += (s, args) =>
            {
                _smoothCenterTimer.Stop();
                if (ViewModel.ActiveLyricLine != null && !ViewModel.IsUserScrolledAway)
                {
                    _isProgrammaticScrolling = true;
                    _programmaticScrollResetTimer?.Stop();
                    _programmaticScrollResetTimer?.Start();
                    CenterLyricContainer(ViewModel.ActiveLyricLine, false);
                }
            };
        }

        if (ViewModel.ActiveLyricLine != null)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                ScrollLyricIntoCenter(ViewModel.ActiveLyricLine);
            });
        }

        UpdateResponsiveCoverSize();
        UpdateFullscreenIcon();
        UpdateTitleBarInsets();
        if (ViewModel.IsNowPlayingDrawerOpen && Visibility == Visibility.Visible)
        {
            UpdateDragPassthroughRegions();
        }
    }

    private void UserControl_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_vmPropertyChangedHandler != null)
        {
            ViewModel.PropertyChanged -= _vmPropertyChangedHandler;
        }
        ViewModel.ActiveLyricChanged -= ViewModel_ActiveLyricChanged;
        LyricsListView.VerticalOffsetChanged -= LyricsListView_VerticalOffsetChanged;
        SizeChanged -= NowPlayingDrawerControl_SizeChanged;
        HeaderBarGrid.SizeChanged -= HeaderLayout_SizeChanged;
        HeaderCenterSyncPanel.SizeChanged -= HeaderLayout_SizeChanged;
        if (_subscribedXamlRoot != null)
        {
            _subscribedXamlRoot.Changed -= XamlRoot_Changed;
            _subscribedXamlRoot = null;
        }
        _programmaticScrollResetTimer?.Stop();
        _smoothCenterTimer?.Stop();
        ReleaseHiddenBitmaps();
        _textRefreshStoryboard?.Stop();
        _textRefreshStoryboard = null;
    }

    public void ReleaseHiddenBitmaps()
    {
        unchecked { ++_coverTransitionId; }
        _pendingCoverUrl = null;
        _currentDisplayedCoverUrl = null;
        _crossfadeStoryboard?.Stop();
        _crossfadeStoryboard = null;
        if (CoverImageNext != null)
        {
            CoverImageNext.Opacity = 0.0;
            CoverImageNext.Source = null;
        }
        if (AmbientGlowNext != null)
        {
            AmbientGlowNext.Opacity = 0.0;
            AmbientGlowNext.Source = null;
        }
        if (CoverImageCurrent != null)
        {
            CoverImageCurrent.Source = null;
        }
        if (AmbientGlowCurrent != null)
        {
            AmbientGlowCurrent.Source = null;
        }
    }

    private void NowPlayingDrawerControl_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveCoverSize();
    }

    private void HeaderLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel.IsNowPlayingDrawerOpen && Visibility == Visibility.Visible)
        {
            UpdateTitleBarInsets();
            UpdateDragPassthroughRegions();
        }
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (ViewModel.IsNowPlayingDrawerOpen && Visibility == Visibility.Visible)
        {
            UpdateTitleBarInsets();
            UpdateDragPassthroughRegions();
        }
    }

    private void UpdateResponsiveCoverSize()
    {
        if (CoverContainer == null || ActualHeight <= 0) return;
        double size = Math.Clamp(ActualHeight - 430, 180, 340);
        if (Math.Abs(CoverContainer.Width - size) > 1.0)
        {
            CoverContainer.Width = size;
            CoverContainer.Height = size;
        }
    }

    public void UpdateDragPassthroughRegions()
    {
        try
        {
            if (App.MainWindow?.AppWindow == null || XamlRoot == null || Visibility != Visibility.Visible)
            {
                return;
            }

            var nonClientInputSrc = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(App.MainWindow.AppWindow.Id);
            double scale = XamlRoot.RasterizationScale;
            if (scale <= 0) scale = 1.0;

            var rects = new System.Collections.Generic.List<Windows.Graphics.RectInt32>(3);
            void AddElementRect(FrameworkElement? el)
            {
                if (el == null || el.Visibility != Visibility.Visible || el.ActualWidth <= 0 || el.ActualHeight <= 0)
                {
                    return;
                }

                var bounds = el.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, el.ActualWidth, el.ActualHeight));
                if (bounds.Width <= 0 || bounds.Height <= 0)
                {
                    return;
                }

                rects.Add(new Windows.Graphics.RectInt32(
                    (int)Math.Floor(bounds.X * scale),
                    (int)Math.Floor(bounds.Y * scale),
                    (int)Math.Ceiling(bounds.Width * scale),
                    (int)Math.Ceiling(bounds.Height * scale)));
            }

            AddElementRect(HeaderLeftInteractivePanel);
            AddElementRect(HeaderCenterSyncPanel);
            AddElementRect(HeaderRightInteractivePanel);

            nonClientInputSrc.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, rects.ToArray());
        }
        catch { }
    }

    public void ClearDragPassthroughRegions()
    {
        try
        {
            if (App.MainWindow?.AppWindow == null) return;
            var nonClientInputSrc = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(App.MainWindow.AppWindow.Id);
            nonClientInputSrc.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, Array.Empty<Windows.Graphics.RectInt32>());
        }
        catch { }
    }

    public void UpdateTitleBarInsets()
    {
        try
        {
            if (App.MainWindow?.AppWindow != null)
            {
                if (App.MainWindow.IsFullScreen)
                {
                    HeaderBarGrid.Margin = new Thickness(0, 0, 0, 0);
                    return;
                }

                if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported() &&
                    App.MainWindow.AppWindow.TitleBar != null)
                {
                    var titleBar = App.MainWindow.AppWindow.TitleBar;
                    double scale = XamlRoot?.RasterizationScale ?? 1.0;
                    if (scale > 0 && titleBar.RightInset > 0)
                    {
                        double rightMargin = titleBar.RightInset / scale;
                        HeaderBarGrid.Margin = new Thickness(0, 0, rightMargin, 0);
                        return;
                    }
                }
            }
        }
        catch { }

        HeaderBarGrid.Margin = new Thickness(0, 0, 140, 0);
    }

    private void ViewModel_ActiveLyricChanged(object? sender, LyricLine? line)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (line != null && ViewModel.IsLyricsTab && !ViewModel.IsUserScrolledAway && ViewModel.IsAutoScrollEnabled && ViewModel.IsNowPlayingDrawerOpen)
            {
                ScrollLyricIntoCenter(line);
            }
        });
    }

    private void LyricsListView_VerticalOffsetChanged(object? sender, double offset)
    {
        if (_isProgrammaticScrolling)
        {
            return;
        }

        if (ViewModel.ActiveLyricLine != null && !ViewModel.IsUserScrolledAway)
        {
            ViewModel.IsUserScrolledAway = true;
        }
    }

    private void ScrollLyricIntoCenter(LyricLine line)
    {
        if (LyricsListView == null || line == null)
        {
            return;
        }

        _isProgrammaticScrolling = true;
        _programmaticScrollResetTimer?.Stop();
        _programmaticScrollResetTimer?.Start();

        bool centered = CenterLyricContainer(line, false);
        if (!centered)
        {
            LyricsListView.ScrollIntoView(line);
            _smoothCenterTimer?.Stop();
            _smoothCenterTimer?.Start();
        }
    }

    private bool CenterLyricContainer(LyricLine line, bool disableAnimation)
    {
        try
        {
            var sv = LyricsListView.InnerScrollViewer;
            if (sv == null)
            {
                return false;
            }

            var container = LyricsListView.ContainerFromItem(line) as ListViewItem;
            if (container == null)
            {
                return false;
            }

            var transform = container.TransformToVisual(sv);
            var pt = transform.TransformPoint(new Windows.Foundation.Point(0, 0));

            double targetOffset = sv.VerticalOffset + pt.Y - (sv.ViewportHeight / 2.0) + (container.ActualHeight / 2.0);
            targetOffset = Math.Max(0, Math.Min(targetOffset, sv.ScrollableHeight));

            sv.ChangeView(null, targetOffset, null, disableAnimation);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void LyricsListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LyricLine line && !line.IsSectionHeader && line.HasTimestamp && line.Timestamp >= TimeSpan.Zero)
        {
            ViewModel.SeekToLyricCommand.Execute(line);
            ScrollLyricIntoCenter(line);
        }
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.ToggleFullScreen();
        UpdateFullscreenIcon();
        UpdateTitleBarInsets();
    }

    public void UpdateFullscreenIcon()
    {
        if (FullscreenIcon == null) return;
        bool isFull = App.MainWindow?.IsFullScreen == true;
        FullscreenIcon.Glyph = isFull ? "\uE1D9" : "\uE740"; // Exit vs Enter Fullscreen
    }

    public void AnimateOpen()
    {
        _currentTransition?.Stop();
        _currentTransition = null;

        UpdateTitleBarInsets();

        Visibility = Visibility.Visible;
        IsHitTestVisible = true;

        UpdateFullscreenIcon();
        CoverImageNext.Opacity = 0.0;
        CoverImageNext.Source = null;
        AmbientGlowNext.Opacity = 0.0;
        AmbientGlowNext.Source = null;
        string? hdUrl = ViewModel.HdCoverUrl;
        if (!string.IsNullOrEmpty(hdUrl) &&
            Uri.TryCreate(hdUrl, UriKind.Absolute, out var hdUri) &&
            (CoverImageCurrent.Source == null || !string.Equals(_currentDisplayedCoverUrl, hdUrl, StringComparison.OrdinalIgnoreCase)))
        {
            _currentDisplayedCoverUrl = hdUrl;
            var bmp = new BitmapImage(hdUri)
            {
                DecodePixelWidth = 500,
                DecodePixelType = DecodePixelType.Logical
            };
            CoverImageCurrent.Source = bmp;
            AmbientGlowCurrent.Source = bmp;
        }

        if (ViewModel.ActiveLyricLine != null)
        {
            ScrollLyricIntoCenter(ViewModel.ActiveLyricLine);
        }

        var sb = new Storyboard();

        // 1. Root Slide Up (50 -> 0)
        var slideAnim = new DoubleAnimation
        {
            From = DrawerTranslateTransform.Y != 0 ? DrawerTranslateTransform.Y : 50.0,
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(300),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slideAnim, DrawerTranslateTransform);
        Storyboard.SetTargetProperty(slideAnim, "Y");
        sb.Children.Add(slideAnim);

        // 2. Root Fade In (0 -> 1)
        var fadeAnim = new DoubleAnimation
        {
            From = RootDrawerGrid.Opacity < 1.0 ? RootDrawerGrid.Opacity : 0.0,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(260),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fadeAnim, RootDrawerGrid);
        Storyboard.SetTargetProperty(fadeAnim, "Opacity");
        sb.Children.Add(fadeAnim);

        // 3. Cover Scale In (0.94 -> 1.0)
        var scaleXAnim = new DoubleAnimation
        {
            From = CoverScaleTransform.ScaleX != 1.0 ? CoverScaleTransform.ScaleX : 0.94,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(320),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(scaleXAnim, CoverScaleTransform);
        Storyboard.SetTargetProperty(scaleXAnim, "ScaleX");
        sb.Children.Add(scaleXAnim);

        var scaleYAnim = new DoubleAnimation
        {
            From = CoverScaleTransform.ScaleY != 1.0 ? CoverScaleTransform.ScaleY : 0.94,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(320),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(scaleYAnim, CoverScaleTransform);
        Storyboard.SetTargetProperty(scaleYAnim, "ScaleY");
        sb.Children.Add(scaleYAnim);

        sb.Completed += (s, e) =>
        {
            _currentTransition = null;
            RootDrawerGrid.Opacity = 1.0;
            DrawerTranslateTransform.Y = 0.0;
            CoverScaleTransform.ScaleX = 1.0;
            CoverScaleTransform.ScaleY = 1.0;
        };

        _currentTransition = sb;
        sb.Begin();

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (ViewModel.IsNowPlayingDrawerOpen && Visibility == Visibility.Visible)
            {
                UpdateLayout();
                UpdateTitleBarInsets();
                App.MainWindow?.SetTitleBar(TitleBarDragRegion);
                UpdateDragPassthroughRegions();
            }
        });
    }

    private Storyboard? _crossfadeStoryboard;
    private string? _currentDisplayedCoverUrl;
    private int _coverTransitionId;
    private string? _pendingCoverUrl;

    public void AnimateTrackChange()
    {
        string? newUrl = ViewModel.HdCoverUrl;

        // Reset lyrics scroll to top instantly on track switch so container layout doesn't jump
        if (LyricsListView != null)
        {
            _smoothCenterTimer?.Stop();
            _isProgrammaticScrolling = true;
            LyricsListView.InnerScrollViewer?.ChangeView(null, 0, null, true);
            _programmaticScrollResetTimer?.Stop();
            _isProgrammaticScrolling = false;
        }

        // If drawer is closed or not visible, do not decode heavy bitmaps
        if (!ViewModel.IsNowPlayingDrawerOpen || Visibility != Visibility.Visible)
        {
            _currentDisplayedCoverUrl = null;
            unchecked { ++_coverTransitionId; }
            _pendingCoverUrl = null;
            _crossfadeStoryboard?.Stop();
            _crossfadeStoryboard = null;
            CoverImageNext.Opacity = 0.0;
            CoverImageNext.Source = null;
            AmbientGlowNext.Opacity = 0.0;
            AmbientGlowNext.Source = null;
            CoverImageCurrent.Source = null;
            AmbientGlowCurrent.Source = null;
            return;
        }

        // Gentle text refresh: opacity from 0.65 -> 1.0 (no vertical bouncing!)
        AnimateTextSoftRefresh();

        // Cancel an obsolete load even when returning to the currently displayed cover.
        if (!string.Equals(_pendingCoverUrl, newUrl, StringComparison.OrdinalIgnoreCase))
        {
            unchecked { ++_coverTransitionId; }
            _pendingCoverUrl = null;
            _crossfadeStoryboard?.Stop();
            _crossfadeStoryboard = null;
            CoverImageNext.Opacity = 0.0;
            CoverImageNext.Source = null;
            AmbientGlowNext.Opacity = 0.0;
            AmbientGlowNext.Source = null;
        }

        if (string.IsNullOrWhiteSpace(newUrl))
        {
            _currentDisplayedCoverUrl = null;
            CoverImageCurrent.Source = null;
            AmbientGlowCurrent.Source = null;
            return;
        }

        if (!string.Equals(_pendingCoverUrl, newUrl, StringComparison.OrdinalIgnoreCase))
        {
            StartTwoLayerCrossfade(newUrl);
        }
    }

    private void StartTwoLayerCrossfade(string newUrl)
    {
        _pendingCoverUrl = null;
        _crossfadeStoryboard?.Stop();
        _crossfadeStoryboard = null;

        int transitionId = unchecked(++_coverTransitionId);

        // If previous crossfade was in progress, promote its bitmap to current immediately
        if (CoverImageNext.Source != null && CoverImageNext.Opacity > 0)
        {
            CoverImageCurrent.Source = CoverImageNext.Source;
            AmbientGlowCurrent.Source = AmbientGlowNext.Source;
            CoverImageNext.Opacity = 0.0;
            CoverImageNext.Source = null;
            AmbientGlowNext.Opacity = 0.0;
            AmbientGlowNext.Source = null;
        }

        if (!Uri.TryCreate(newUrl, UriKind.Absolute, out var uri))
        {
            return;
        }

        _pendingCoverUrl = newUrl;
        var newBitmap = new BitmapImage()
        {
            DecodePixelWidth = 500,
            DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Logical
        };
        bool hasFaded = false;

        void TriggerFade()
        {
            if (hasFaded || transitionId != _coverTransitionId) return;
            hasFaded = true;

            void CommitCover()
            {
                if (transitionId != _coverTransitionId) return;
                _crossfadeStoryboard?.Stop();
                _crossfadeStoryboard = null;
                CoverImageCurrent.Source = newBitmap;
                CoverImageNext.Opacity = 0.0;
                CoverImageNext.Source = null;

                AmbientGlowCurrent.Source = newBitmap;
                AmbientGlowNext.Opacity = 0.0;
                AmbientGlowNext.Source = null;

                _currentDisplayedCoverUrl = newUrl;
                _pendingCoverUrl = null;
            }

            if (!Helpers.PlayerAnimations.Enabled)
            {
                CommitCover();
                return;
            }

            var sb = new Storyboard();
            void Transition(DependencyObject target, string property, double from, double to)
            {
                var animation = new DoubleAnimationUsingKeyFrames();
                animation.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
                animation.KeyFrames.Add(new SplineDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(220),
                    Value = to,
                    KeySpline = new KeySpline
                    {
                        ControlPoint1 = new Windows.Foundation.Point(0.22, 1),
                        ControlPoint2 = new Windows.Foundation.Point(0.36, 1)
                    }
                });
                Storyboard.SetTarget(animation, target);
                Storyboard.SetTargetProperty(animation, property);
                sb.Children.Add(animation);
            }

            Transition(NextCoverTransform, "TranslateX", ViewModel.IsPreviousTrackTransition ? -24 : 24, 0);
            Transition(NextCoverTransform, "ScaleX", 0.96, 1);
            Transition(NextCoverTransform, "ScaleY", 0.96, 1);
            Transition(CoverImageNext, "Opacity", 0, 1);
            Transition(AmbientGlowNext, "Opacity", 0, 0.40);
            sb.Completed += (_, _) => CommitCover();
            _crossfadeStoryboard = sb;
            sb.Begin();
        }

        // Consecutive tracks from one album can reuse the decoded bitmap.
        if (_currentDisplayedCoverUrl == newUrl && CoverImageCurrent.Source is BitmapImage current)
        {
            newBitmap = current;
            CoverImageNext.Source = current;
            AmbientGlowNext.Source = current;
            TriggerFade();
            return;
        }

        newBitmap.ImageOpened += (s, e) => TriggerFade();
        newBitmap.ImageFailed += (s, e) =>
        {
            if (transitionId != _coverTransitionId) return;
            _pendingCoverUrl = null;
            CoverImageNext.Source = null;
            AmbientGlowNext.Source = null;
        };

        // Subscribe before starting the load, including when the image is cached.
        CoverImageNext.Opacity = 0.0;
        CoverImageNext.Source = newBitmap;
        AmbientGlowNext.Opacity = 0.0;
        AmbientGlowNext.Source = newBitmap;
        newBitmap.UriSource = uri;
    }

    private void AnimateTextSoftRefresh()
    {
        _textRefreshStoryboard?.Stop();
        var sb = new Storyboard();
        var textAnim = new DoubleAnimation
        {
            From = 0.65,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(textAnim, TrackInfoPanel);
        Storyboard.SetTargetProperty(textAnim, "Opacity");
        sb.Children.Add(textAnim);
        sb.Completed += (s, e) =>
        {
            if (ReferenceEquals(_textRefreshStoryboard, sb))
            {
                _textRefreshStoryboard = null;
            }
        };
        _textRefreshStoryboard = sb;
        sb.Begin();
    }

    public void AnimateClose(Action? onCompleted = null)
    {
        _currentTransition?.Stop();
        _currentTransition = null;
        unchecked { ++_coverTransitionId; }
        _pendingCoverUrl = null;
        _crossfadeStoryboard?.Stop();
        _crossfadeStoryboard = null;
        _textRefreshStoryboard?.Stop();
        _textRefreshStoryboard = null;

        IsHitTestVisible = false;

        var sb = new Storyboard();

        // 1. Root Slide Down (current Y -> 50)
        var slideAnim = new DoubleAnimation
        {
            From = DrawerTranslateTransform.Y,
            To = 50.0,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(slideAnim, DrawerTranslateTransform);
        Storyboard.SetTargetProperty(slideAnim, "Y");
        sb.Children.Add(slideAnim);

        // 2. Root Fade Out (current Opacity -> 0)
        var fadeAnim = new DoubleAnimation
        {
            From = RootDrawerGrid.Opacity,
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(190),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(fadeAnim, RootDrawerGrid);
        Storyboard.SetTargetProperty(fadeAnim, "Opacity");
        sb.Children.Add(fadeAnim);

        // 3. Cover Scale Out (current Scale -> 0.94)
        var scaleXAnim = new DoubleAnimation
        {
            From = CoverScaleTransform.ScaleX,
            To = 0.94,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(scaleXAnim, CoverScaleTransform);
        Storyboard.SetTargetProperty(scaleXAnim, "ScaleX");
        sb.Children.Add(scaleXAnim);

        var scaleYAnim = new DoubleAnimation
        {
            From = CoverScaleTransform.ScaleY,
            To = 0.94,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(scaleYAnim, CoverScaleTransform);
        Storyboard.SetTargetProperty(scaleYAnim, "ScaleY");
        sb.Children.Add(scaleYAnim);

        sb.Completed += (s, e) =>
        {
            _currentTransition = null;
            Visibility = Visibility.Collapsed;
            IsHitTestVisible = false;
            RootDrawerGrid.Opacity = 0.0;
            DrawerTranslateTransform.Y = 50.0;
            CoverScaleTransform.ScaleX = 0.94;
            CoverScaleTransform.ScaleY = 0.94;
            if (!ViewModel.IsNowPlayingDrawerOpen)
            {
                ReleaseHiddenBitmaps();
            }
            onCompleted?.Invoke();
        };

        _currentTransition = sb;
        sb.Begin();

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (ViewModel.IsNowPlayingDrawerOpen && Visibility == Visibility.Visible)
            {
                UpdateLayout();
                UpdateTitleBarInsets();
                App.MainWindow?.SetTitleBar(TitleBarDragRegion);
                UpdateDragPassthroughRegions();
            }
        });
    }

    private async void DrawerTrackOptionsFlyout_Opening(object? sender, object e)
    {
        await ViewModel.PopulatePlaylistSubItemAsync(DrawerAddToPlaylistSubItem);
    }
}

