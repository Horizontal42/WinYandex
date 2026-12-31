#nullable enable

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using YMusic.WinUI.Models;

namespace YMusic.WinUI.Converters;

public sealed class StringToImageSourceConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is string url && !string.IsNullOrWhiteSpace(url))
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var bmp = new BitmapImage(uri);
                int decodePx = 0;
                if (parameter is int i && i > 0)
                {
                    decodePx = i;
                }
                else if (parameter is string s && int.TryParse(s, out int parsed) && parsed > 0)
                {
                    decodePx = parsed;
                }

                if (decodePx > 0)
                {
                    bmp.DecodePixelWidth = decodePx;
                    bmp.DecodePixelType = DecodePixelType.Logical;
                }
                return bmp;
            }
        }

        return null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToAccentBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush FallbackBrush = new(Windows.UI.Color.FromArgb(255, 255, 204, 0));
    private static readonly SolidColorBrush SecondaryFallbackBrush = new(Windows.UI.Color.FromArgb(180, 255, 255, 255));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            return Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var a) && a is Brush ab ? ab : FallbackBrush;
        }

        return Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var s) && s is Brush sb ? sb : SecondaryFallbackBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class RepeatToAccentBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush FallbackBrush = new(Windows.UI.Color.FromArgb(255, 255, 204, 0));
    private static readonly SolidColorBrush SecondaryFallbackBrush = new(Windows.UI.Color.FromArgb(180, 255, 255, 255));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is RepeatMode mode && mode != RepeatMode.None)
        {
            return Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var a) && a is Brush ab ? ab : FallbackBrush;
        }

        return Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var s) && s is Brush sb ? sb : SecondaryFallbackBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool b = value switch
        {
            bool flag => flag,
            null => false,
            _ => true
        };

        bool shouldInvert = Invert;
        if (parameter is string paramStr && paramStr.Equals("invert", StringComparison.OrdinalIgnoreCase))
        {
            shouldInvert = !shouldInvert;
        }

        if (shouldInvert)
        {
            b = !b;
        }

        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class NotNullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool hasValue = value != null;
        if (value is int count) hasValue = count > 0;
        else if (value is long lCount) hasValue = lCount > 0;
        else if (value is string s) hasValue = !string.IsNullOrWhiteSpace(s);

        bool shouldInvert = Invert;
        if (parameter is string paramStr && paramStr.Equals("invert", StringComparison.OrdinalIgnoreCase))
        {
            shouldInvert = !shouldInvert;
        }

        if (shouldInvert)
        {
            hasValue = !hasValue;
        }

        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (parameter != null)
        {
            string valStr = value?.ToString() ?? string.Empty;
            string paramStr = parameter.ToString() ?? string.Empty;
            return string.Equals(valStr, paramStr, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        bool isNull = value == null;
        if (value is int count) isNull = count <= 0;
        else if (value is long lCount) isNull = lCount <= 0;
        else if (value is string s) isNull = string.IsNullOrWhiteSpace(s);

        return isNull ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}


public sealed class SecondsToTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        double seconds = 0;
        if (value is double d) seconds = d;
        else if (value is float f) seconds = f;
        else if (value is int i) seconds = i;
        else if (value is string s && double.TryParse(s, out var parsed)) seconds = parsed;

        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        var ts = TimeSpan.FromSeconds(seconds);
        return ts.Hours > 0
            ? ts.ToString(@"h\:mm\:ss")
            : ts.ToString(@"m\:ss");
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToLikeBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush LikedBrush = new(Windows.UI.Color.FromArgb(255, 255, 64, 129));
    private static readonly SolidColorBrush SecondaryFallbackBrush = new(Windows.UI.Color.FromArgb(180, 255, 255, 255));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            return LikedBrush;
        }

        return Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var s) && s is Brush sb ? sb : SecondaryFallbackBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToLikeGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            return "\uEB52";
        }

        return "\uEB51";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToLikeButtonTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isEn = App.Loc?.CurrentLanguage == "en";
        return value is bool b && b 
            ? (isEn ? "In Favorites" : "В избранном") 
            : (isEn ? "Favorite" : "В избранное");
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToLikeTooltipConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isEn = App.Loc?.CurrentLanguage == "en";
        return value is bool b && b 
            ? (isEn ? "Remove from Favorites" : "Удалить из избранного") 
            : (isEn ? "Add to Favorites" : "Добавить в избранное");
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToLikeMenuTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isEn = App.Loc?.CurrentLanguage == "en";
        return value is bool b && b 
            ? (isEn ? "Remove from Favorites" : "Удалить из избранного") 
            : (isEn ? "Add to Favorites" : "Добавить в избранное");
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToTrackTitleBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush FallbackAccentTextBrush = new(Windows.UI.Color.FromArgb(255, 96, 205, 255));
    private static readonly SolidColorBrush FallbackPrimaryTextBrush = new(Windows.UI.Color.FromArgb(255, 255, 255, 255));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool isCurrent && isCurrent)
        {
            if (Application.Current.Resources.TryGetValue("AccentTextFillColorPrimaryBrush", out var accentText) && accentText is Brush atb)
            {
                return atb;
            }
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentFill) && accentFill is Brush afb)
            {
                return afb;
            }
            return FallbackAccentTextBrush;
        }

        if (Application.Current.Resources.TryGetValue("TextFillColorPrimaryBrush", out var primaryText) && primaryText is Brush ptb)
        {
            return ptb;
        }

        return FallbackPrimaryTextBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToTrackHighlightBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush FallbackHighlightBrush = new(Windows.UI.Color.FromArgb(20, 234, 179, 8));
    private static readonly SolidColorBrush TransparentBrush = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    private static Windows.UI.Color _cachedAccentColor;
    private static SolidColorBrush? _cachedAccentHighlightBrush;

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool isCurrent && isCurrent)
        {
            if (Application.Current.Resources.TryGetValue("TrackActiveHighlightBrush", out var liveBrush) && liveBrush is Brush lb)
            {
                return lb;
            }
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentBrush) && accentBrush is SolidColorBrush scb)
            {
                if (_cachedAccentHighlightBrush == null || _cachedAccentColor != scb.Color)
                {
                    _cachedAccentColor = scb.Color;
                    _cachedAccentHighlightBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(20, scb.Color.R, scb.Color.G, scb.Color.B));
                }
                return _cachedAccentHighlightBrush;
            }
            if (Application.Current.Resources.TryGetValue("SystemAccentColor", out var accentObj) && accentObj is Windows.UI.Color c)
            {
                if (_cachedAccentHighlightBrush == null || _cachedAccentColor != c)
                {
                    _cachedAccentColor = c;
                    _cachedAccentHighlightBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(20, c.R, c.G, c.B));
                }
                return _cachedAccentHighlightBrush;
            }
            return FallbackHighlightBrush;
        }

        return TransparentBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToTrackHighlightBorderBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush FallbackBorderBrush = new(Windows.UI.Color.FromArgb(58, 234, 179, 8));
    private static readonly SolidColorBrush TransparentBrush = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    private static Windows.UI.Color _cachedAccentColor;
    private static SolidColorBrush? _cachedAccentBorderBrush;

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool isCurrent && isCurrent)
        {
            if (Application.Current.Resources.TryGetValue("TrackActiveBorderBrush", out var liveBrush) && liveBrush is Brush lb)
            {
                return lb;
            }
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentBrush) && accentBrush is SolidColorBrush scb)
            {
                if (_cachedAccentBorderBrush == null || _cachedAccentColor != scb.Color)
                {
                    _cachedAccentColor = scb.Color;
                    _cachedAccentBorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(58, scb.Color.R, scb.Color.G, scb.Color.B));
                }
                return _cachedAccentBorderBrush;
            }
            return FallbackBorderBrush;
        }

        return TransparentBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToPillBackgroundConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isSelected = false;
        if (value is bool b)
        {
            isSelected = b;
        }
        else if (value is int intVal && parameter != null)
        {
            if (int.TryParse(parameter.ToString(), out int targetInt))
            {
                isSelected = intVal == targetInt;
            }
        }
        else if (value != null && parameter != null)
        {
            isSelected = string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        if (isSelected)
        {
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accent) && accent is Brush ab)
                return ab;
            return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 204, 0));
        }

        if (Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var card) && card is Brush cb)
            return cb;

        return new SolidColorBrush(Windows.UI.Color.FromArgb(20, 255, 255, 255));
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToSegmentBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush TransparentBrush = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isSelected = false;
        if (value is bool b)
        {
            isSelected = b;
        }
        else if (value is int intVal && parameter != null)
        {
            if (int.TryParse(parameter.ToString(), out int targetInt))
            {
                isSelected = intVal == targetInt;
            }
        }
        else if (value != null && parameter != null)
        {
            isSelected = string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        if (isSelected)
        {
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accent) && accent is Brush ab)
                return ab;
            return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 204, 0));
        }

        return TransparentBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToPillForegroundConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isSelected = false;
        if (value is bool b)
        {
            isSelected = b;
        }
        else if (value is int intVal && parameter != null)
        {
            if (int.TryParse(parameter.ToString(), out int targetInt))
            {
                isSelected = intVal == targetInt;
            }
        }
        else if (value != null && parameter != null)
        {
            isSelected = string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        if (isSelected)
        {
            if (Application.Current.Resources.TryGetValue("TextOnAccentFillColorPrimaryBrush", out var onAccent) && onAccent is Brush oab)
                return oab;
            return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0));
        }

        if (Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var sec) && sec is Brush sb)
            return sb;

        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 200, 200, 200));
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToPinGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is bool b && b ? "\uE840" : "\uE718";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToPinTooltipConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isEn = App.Loc?.CurrentLanguage == "en";
        return value is bool b && b 
            ? (isEn ? "Unpin from top" : "Открепить") 
            : (isEn ? "Pin to top" : "Закрепить вверху");
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToPinButtonTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isEn = App.Loc?.CurrentLanguage == "en";
        return value is bool b && b 
            ? (isEn ? "Pinned" : "Закреплено") 
            : (isEn ? "Pin" : "Закрепить");
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToPinMenuTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        bool isEn = App.Loc?.CurrentLanguage == "en";
        return value is bool b && b 
            ? (isEn ? "Unpin from top" : "Открепить") 
            : (isEn ? "Pin to top" : "Закрепить вверху");
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToPinForegroundBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accent) && accent is Brush ab)
                return ab;
            return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 204, 0));
        }

        if (Application.Current.Resources.TryGetValue("TextFillColorPrimaryBrush", out var primary) && primary is Brush pb)
            return pb;

        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToSubtleHighlightBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush TransparentBrush = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            if (Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var brush) && brush is Brush sb)
            {
                return sb;
            }
            return new SolidColorBrush(Windows.UI.Color.FromArgb(30, 255, 255, 255));
        }

        return TransparentBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class ActiveLyricToForegroundConverter : IValueConverter
{
    private static readonly SolidColorBrush ActiveBrush = new(Windows.UI.Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush PastBrush = new(Windows.UI.Color.FromArgb(120, 255, 255, 255));
    private static readonly SolidColorBrush FutureBrush = new(Windows.UI.Color.FromArgb(215, 255, 255, 255));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is LyricLine line)
        {
            if (line.IsActive) return ActiveBrush;
            if (line.IsPast) return PastBrush;
            return FutureBrush;
        }

        return ActiveBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}

public sealed class BoolToPreSaveBadgeBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush PreSaveBrush = new(Windows.UI.Color.FromArgb(42, 139, 92, 246));
    private static readonly SolidColorBrush FallbackBrush = new(Windows.UI.Color.FromArgb(20, 255, 255, 255));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            return PreSaveBrush;
        }

        return Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var res) && res is Brush br ? br : FallbackBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed class BoolToPreSaveBadgeForegroundConverter : IValueConverter
{
    private static readonly SolidColorBrush LavenderBrush = new(Windows.UI.Color.FromArgb(255, 196, 181, 253));
    private static readonly SolidColorBrush FallbackBrush = new(Windows.UI.Color.FromArgb(180, 255, 255, 255));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            return LavenderBrush;
        }

        return Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var res) && res is Brush br ? br : FallbackBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed class BoolToPreSaveBadgeBorderConverter : IValueConverter
{
    private static readonly SolidColorBrush PreSaveBorderBrush = new(Windows.UI.Color.FromArgb(70, 139, 92, 246));
    private static readonly SolidColorBrush TransparentBrush = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            return PreSaveBorderBrush;
        }

        return TransparentBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}


public sealed class HexToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush TransparentBrush = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            if (Cache.TryGetValue(hex, out var cached))
            {
                return cached;
            }
            var col = YMusic.WinUI.Services.Implementations.ThemeService.ParseHex(hex);
            var brush = new SolidColorBrush(col);
            if (Cache.Count > 128)
            {
                Cache.Clear();
            }
            Cache[hex] = brush;
            return brush;
        }
        return TransparentBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed class BoolToPresetBorderBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accent) && accent is Brush ab)
                return ab;
            return new SolidColorBrush(Windows.UI.Color.FromArgb(255, 234, 179, 8));
        }

        if (Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var cardStroke) && cardStroke is Brush cb)
            return cb;

        return new SolidColorBrush(Windows.UI.Color.FromArgb(20, 255, 255, 255));
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public sealed class BoolToPresetBackgroundBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool b && b)
        {
            if (Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var subtle) && subtle is Brush sb)
                return sb;
            return new SolidColorBrush(Windows.UI.Color.FromArgb(32, 255, 255, 255));
        }

        if (Application.Current.Resources.TryGetValue("CardBackgroundFillColorSecondaryBrush", out var cardSec) && cardSec is Brush csb)
            return csb;

        return new SolidColorBrush(Windows.UI.Color.FromArgb(20, 255, 255, 255));
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}
