using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace YMusic.WinUI.Views.Controls;

// The final child groups the track filters. Use the actual space beside the cover,
// since the navigation pane, localized labels and playlist ownership all affect fit.
public sealed class CollectionToolbar : Panel
{
    private const double Gap = 6;
    private const double RowGap = 8;
    private const double FilterGap = 16;

    protected override Size MeasureOverride(Size availableSize) => LayoutItems(availableSize.Width, false);

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutItems(finalSize.Width, true);
        return finalSize;
    }

    private Size LayoutItems(double width, bool arrange)
    {
        bool finiteWidth = !double.IsInfinity(width) && !double.IsNaN(width);
        double x = 0, y = 0, rowHeight = 0, used = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (child.Visibility == Visibility.Collapsed) continue;

            if (!arrange) child.Measure(new Size(finiteWidth ? width : double.PositiveInfinity, double.PositiveInfinity));
            bool filters = i == Children.Count - 1;
            double itemWidth = finiteWidth ? Math.Min(width, child.DesiredSize.Width) : child.DesiredSize.Width;
            double gap = x == 0 ? 0 : filters ? FilterGap : Gap;
            if (filters && child is FrameworkElement group && !double.IsInfinity(group.MaxWidth) && !double.IsNaN(group.MaxWidth))
            {
                // Keep the search width stable while typing or changing the sort label.
                itemWidth = finiteWidth ? Math.Min(width, group.MaxWidth) : group.MaxWidth;
                if (finiteWidth)
                {
                    double remaining = width - x - gap;
                    if (remaining >= group.MaxWidth - 24) itemWidth = Math.Min(itemWidth, remaining);
                }
            }
            if (finiteWidth && x > 0 && x + gap + itemWidth > width)
            {
                y += rowHeight + RowGap;
                rowHeight = 0;
                x = 0;
            }
            else
            {
                x += gap;
            }

            if (arrange && filters && finiteWidth && x > 0) x = width - itemWidth;
            if (arrange) child.Arrange(new Rect(x, y, itemWidth, child.DesiredSize.Height));
            x += itemWidth;
            used = Math.Max(used, x);
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
        }
        return new Size(used, y + rowHeight);
    }
}
