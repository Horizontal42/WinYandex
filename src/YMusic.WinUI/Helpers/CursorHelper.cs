#nullable enable

using System.Linq.Expressions;
using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;

namespace YMusic.WinUI.Helpers;

public static class CursorHelper
{
    private static InputCursor? _handCursor;
    public static InputCursor HandCursor => _handCursor ??= InputSystemCursor.Create(InputSystemCursorShape.Hand);

    public static readonly DependencyProperty UseHandCursorProperty =
        DependencyProperty.RegisterAttached(
            "UseHandCursor",
            typeof(bool),
            typeof(CursorHelper),
            new PropertyMetadata(false, OnUseHandCursorChanged));

    public static bool GetUseHandCursor(DependencyObject obj) => (bool)obj.GetValue(UseHandCursorProperty);
    public static void SetUseHandCursor(DependencyObject obj, bool value) => obj.SetValue(UseHandCursorProperty, value);

    private static readonly Action<UIElement, InputCursor?>? ProtectedCursorSetter = BuildProtectedCursorSetter();

    private static Action<UIElement, InputCursor?>? BuildProtectedCursorSetter()
    {
        try
        {
            var prop = typeof(UIElement).GetProperty(
                "ProtectedCursor",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var setMethod = prop?.SetMethod;
            if (setMethod == null) return null;

            try
            {
                return (Action<UIElement, InputCursor?>)Delegate.CreateDelegate(
                    typeof(Action<UIElement, InputCursor?>), setMethod);
            }
            catch
            {
                var targetParam = Expression.Parameter(typeof(UIElement), "target");
                var valueParam = Expression.Parameter(typeof(InputCursor), "value");
                var call = Expression.Call(targetParam, setMethod, valueParam);
                return Expression.Lambda<Action<UIElement, InputCursor?>>(call, targetParam, valueParam).Compile();
            }
        }
        catch
        {
            return null;
        }
    }

    private static void OnUseHandCursorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        SetCursor(element, e.NewValue is true ? HandCursor : null);
    }

    public static void SetCursor(UIElement element, InputCursor? cursor)
    {
        try
        {
            ProtectedCursorSetter?.Invoke(element, cursor);
        }
        catch
        {
            // Fallback if platform cursor API not supported
        }
    }
}
