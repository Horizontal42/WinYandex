using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Views;

public sealed partial class ShellWindow
{
    private readonly List<KeyboardAccelerator> _historyKeys = new();
    private DispatcherQueueTimer? _windowTimer;
    private RectInt32 _normalBounds;
    private bool _maximized;

    private void InitializeWindowState()
    {
        var settings = App.GetService<ISettingsService>();
        if (settings.WindowWidth > 0 && settings.WindowHeight > 0)
        {
            var bounds = new RectInt32(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight);
            var work = DisplayArea.GetFromRect(bounds, DisplayAreaFallback.Nearest).WorkArea;
            bounds.Width = Math.Min(bounds.Width, work.Width);
            bounds.Height = Math.Min(bounds.Height, work.Height);
            bounds.X = Math.Clamp(bounds.X, work.X, work.X + work.Width - bounds.Width);
            bounds.Y = Math.Clamp(bounds.Y, work.Y, work.Y + work.Height - bounds.Height);
            AppWindow.MoveAndResize(bounds);
        }
        else
        {
            AppWindow.Resize(new SizeInt32(1180, 780));
        }

        _windowTimer = DispatcherQueue.CreateTimer();
        _windowTimer.Interval = TimeSpan.FromMilliseconds(400);
        _windowTimer.IsRepeating = false;
        _windowTimer.Tick += WindowTimer_Tick;
        CaptureWindowState();
        if (settings.IsWindowMaximized && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
            _maximized = true;
        }
    }

    private void CaptureWindowState()
    {
        if (_windowTimer == null || AppWindow.Presenter is not OverlappedPresenter presenter ||
            presenter.State == OverlappedPresenterState.Minimized) return;
        _maximized = presenter.State == OverlappedPresenterState.Maximized;
        if (!_maximized)
        {
            var size = AppWindow.Size;
            var position = AppWindow.Position;
            if (size.Width <= 0 || size.Height <= 0) return;
            _normalBounds = new RectInt32(position.X, position.Y, size.Width, size.Height);
        }
        _windowTimer.Stop();
        _windowTimer.Start();
    }

    private void WindowTimer_Tick(DispatcherQueueTimer sender, object args) => SaveWindowState();

    private void SaveWindowState()
    {
        if (_normalBounds.Width <= 0) return;
        var settings = App.GetService<ISettingsService>();
        settings.WindowWidth = _normalBounds.Width;
        settings.WindowHeight = _normalBounds.Height;
        settings.WindowX = _normalBounds.X;
        settings.WindowY = _normalBounds.Y;
        settings.IsWindowMaximized = _maximized;
    }

    internal void ReleaseWindowState()
    {
        SaveWindowState();
        if (_windowTimer != null)
        {
            _windowTimer.Stop();
            _windowTimer.Tick -= WindowTimer_Tick;
            _windowTimer = null;
        }
        RootGrid.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Root_PointerPressed));
        foreach (var key in _historyKeys)
        {
            key.Invoked -= History_Invoked;
            RootGrid.KeyboardAccelerators.Remove(key);
        }
        _historyKeys.Clear();
    }
}
