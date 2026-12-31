#nullable enable

using System.Windows.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using YMusic.WinUI.Helpers;

namespace YMusic.WinUI.Views.Controls;

public sealed partial class MarqueeTextControl : UserControl
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(
            nameof(Text),
            typeof(string),
            typeof(MarqueeTextControl),
            new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.Register(
            nameof(Command),
            typeof(ICommand),
            typeof(MarqueeTextControl),
            new PropertyMetadata(null, OnCommandChanged));

    public static readonly DependencyProperty CommandParameterProperty =
        DependencyProperty.Register(
            nameof(CommandParameter),
            typeof(object),
            typeof(MarqueeTextControl),
            new PropertyMetadata(null));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    private Storyboard? _storyboard;
    private bool _isPointerOver;
    private RectangleGeometry? _clipGeometry;
    private double _lastWidth = -1;
    private double _lastHeight = -1;
    private double _lastOverflow = -1;
    private long _visibilityCallbackToken;

    public MarqueeTextControl()
    {
        InitializeComponent();
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarqueeTextControl ctrl)
        {
            ctrl.DispatcherQueue?.TryEnqueue(ctrl.UpdateMarquee);
        }
    }

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarqueeTextControl ctrl)
        {
            CursorHelper.SetUseHandCursor(ctrl.RootGrid, e.NewValue != null);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_visibilityCallbackToken == 0)
        {
            _visibilityCallbackToken = RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
            {
                if (Visibility == Visibility.Visible)
                {
                    UpdateMarquee();
                }
                else
                {
                    StopMarqueeAnimation();
                }
            });
        }
        EffectiveViewportChanged -= OnEffectiveViewportChanged;
        EffectiveViewportChanged += OnEffectiveViewportChanged;
        UpdateMarquee();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_visibilityCallbackToken != 0)
        {
            UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityCallbackToken);
            _visibilityCallbackToken = 0;
        }
        EffectiveViewportChanged -= OnEffectiveViewportChanged;
        StopMarqueeAnimation();
    }

    private void OnEffectiveViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        if (_storyboard == null) return;
        if (args.EffectiveViewport.IsEmpty || args.EffectiveViewport.Width <= 0 || args.EffectiveViewport.Height <= 0)
        {
            _storyboard.Pause();
        }
        else if (!_isPointerOver && Visibility == Visibility.Visible)
        {
            _storyboard.Resume();
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 1.0 && _lastHeight > 0 && Math.Abs(e.NewSize.Height - _lastHeight) < 1.0)
        {
            return;
        }
        UpdateMarquee();
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }
        if (Command != null && Command.CanExecute(CommandParameter))
        {
            Command.Execute(CommandParameter);
            e.Handled = true;
        }
    }

    private void OnRootPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOver = true;
        if (Command != null)
        {
            DisplayBlock.Opacity = 0.8;
        }

        if (_storyboard != null && _storyboard.GetCurrentState() == ClockState.Active)
        {
            _storyboard.Pause();
        }
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOver = false;
        DisplayBlock.Opacity = 1.0;

        if (_storyboard != null)
        {
            _storyboard.Resume();
        }
    }

    public void UpdateMarquee()
    {
        if (!IsLoaded || Visibility != Visibility.Visible) return;

        double containerWidth = RootGrid.ActualWidth;
        double containerHeight = RootGrid.ActualHeight;

        if (containerWidth <= 0 || containerHeight <= 0) return;

        if (_clipGeometry == null)
        {
            _clipGeometry = new RectangleGeometry();
            RootGrid.Clip = _clipGeometry;
        }
        if (Math.Abs(containerWidth - _lastWidth) >= 0.5 || Math.Abs(containerHeight - _lastHeight) >= 0.5)
        {
            _clipGeometry.Rect = new Rect(0, 0, containerWidth, containerHeight);
            _lastWidth = containerWidth;
            _lastHeight = containerHeight;
        }

        if (string.IsNullOrEmpty(Text))
        {
            _lastOverflow = 0;
            StopMarqueeAnimation();
            TextTransform.X = 0;
            return;
        }

        DisplayBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double contentWidth = DisplayBlock.DesiredSize.Width;

        if (contentWidth > containerWidth + 4)
        {
            double overflow = (contentWidth - containerWidth) + 14;
            if (_storyboard != null && Math.Abs(overflow - _lastOverflow) < 1.0)
            {
                return;
            }
            _lastOverflow = overflow;
            StartMarqueeAnimation(overflow);
        }
        else
        {
            _lastOverflow = 0;
            StopMarqueeAnimation();
            TextTransform.X = 0;
        }
    }

    private void StartMarqueeAnimation(double overflow)
    {
        StopMarqueeAnimation();

        if (overflow <= 0) return;

        // Comfortable reading speed: ~32 pixels/second
        double scrollDurationSeconds = Math.Max(1.4, overflow / 32.0);

        var storyboard = new Storyboard
        {
            RepeatBehavior = RepeatBehavior.Forever
        };

        var animation = new DoubleAnimationUsingKeyFrames();
        Storyboard.SetTarget(animation, TextTransform);
        Storyboard.SetTargetProperty(animation, "X");

        double t0 = 0.0;
        double t1 = 1.8;
        double t2 = t1 + scrollDurationSeconds;
        double t3 = t2 + 1.8;
        double t4 = t3 + scrollDurationSeconds;
        double tTotal = t4 + 0.8;

        var cubicEase = new CubicEase { EasingMode = EasingMode.EaseInOut };

        // 1. Initial position
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t0)),
            Value = 0
        });

        // 2. Hold at start for 1.8s
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t1)),
            Value = 0
        });

        // 3. Scroll forward to end
        animation.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t2)),
            Value = -overflow,
            EasingFunction = cubicEase
        });

        // 4. Hold at end for 1.8s
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t3)),
            Value = -overflow
        });

        // 5. Scroll backward to start
        animation.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t4)),
            Value = 0,
            EasingFunction = cubicEase
        });

        // 6. Hold at start before loop
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(tTotal)),
            Value = 0
        });

        storyboard.Children.Add(animation);
        _storyboard = storyboard;
        storyboard.Begin();

        if (_isPointerOver)
        {
            storyboard.Pause();
        }
    }

    private void StopMarqueeAnimation()
    {
        if (_storyboard != null)
        {
            _storyboard.Stop();
            _storyboard = null;
        }
        TextTransform.X = 0;
    }
}
