#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace SessionRecovery.Preview;

// A row of buttons that wraps onto another line instead of running past the edge of
// the pane. The Studio's action row has grown a button at a time, and at 1024 wide it
// already reaches the edge: a narrower window or a longer translation would push the
// last action out of sight with nothing to say it was there.
internal sealed class WrapRow : Panel
{
    internal double HorizontalSpacing { get; set; } = 6;
    internal double VerticalSpacing { get; set; } = 6;

    protected override Size MeasureOverride(Size availableSize)
    {
        double limit = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : availableSize.Width;
        double x = 0, y = 0, rowHeight = 0, widest = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var desired = child.DesiredSize;
            if (x > 0 && x + desired.Width > limit)
            {
                y += rowHeight + VerticalSpacing;
                x = 0;
                rowHeight = 0;
            }
            x += desired.Width + HorizontalSpacing;
            widest = Math.Max(widest, x - HorizontalSpacing);
            rowHeight = Math.Max(rowHeight, desired.Height);
        }
        return new Size(double.IsInfinity(limit) ? widest : Math.Min(limit, widest), y + rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, rowHeight = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var desired = child.DesiredSize;
            if (x > 0 && x + desired.Width > finalSize.Width)
            {
                y += rowHeight + VerticalSpacing;
                x = 0;
                rowHeight = 0;
            }
            child.Arrange(new Rect(x, y, desired.Width, desired.Height));
            x += desired.Width + HorizontalSpacing;
            rowHeight = Math.Max(rowHeight, desired.Height);
        }
        return finalSize;
    }
}
#endif
