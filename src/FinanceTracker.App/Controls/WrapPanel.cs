using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace FinanceTracker.App.Controls;

/// <summary>Puts its children side by side, and goes on below when a line is full.</summary>
public sealed partial class WrapPanel : Panel
{
    private const double Gap = 6;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return Place(availableSize.Width, null);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width, (child, at) => child.Arrange(at));
        return finalSize;
    }

    private Size Place(double width, Action<UIElement, Rect>? arrange)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width)
                (x, y, line) = (0, y + line + Gap, 0);
            arrange?.Invoke(child, new Rect(x, y, Math.Min(size.Width, width), size.Height));
            x += size.Width + Gap;
            line = Math.Max(line, size.Height);
            widest = Math.Max(widest, x - Gap);
        }
        return new Size(widest, y + line);
    }
}
