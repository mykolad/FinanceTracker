using FinanceTracker.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FinanceTracker.App.Controls;

/// <summary>
/// Shows all of a text that is cut off when the mouse rests on it, and nothing for one that is there in full. It is for every text at once:
/// what has a tooltip of its own, or is in something that has one, keeps that.
/// </summary>
internal static class WholeText
{
    private static FrameworkElement? _over;
    private static string? _text;
    private static ToolTip? _tip;
    private static DispatcherQueueTimer? _soon;

    /// <summary>Once for the window, and for each dialog and list that opens above it, as those are apart from it.</summary>
    public static void Follow(UIElement root) => root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnMoved), handledEventsToo: true);

    private static void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement at)
            return;
        // What a box to choose from shows doesn't notice the mouse itself.
        var box = Above(at).OfType<ComboBox>().FirstOrDefault();
        var text = at as TextBlock ?? (box is null ? null : VisualTreeHelper.FindElementsInHostCoordinates(e.GetCurrentPoint(null).Position, box, true).OfType<TextBlock>().FirstOrDefault());
        FrameworkElement? on = box ?? (FrameworkElement?)text;
        // The same line can say something else by now, as after an edit.
        if (ReferenceEquals(on, _over) && on is not null && text?.Text == _text)
            return;
        Close();
        if (text is not null && on is not null && IsCut(text) && !Above(on).Any(o => ToolTipService.GetToolTip(o) is not null))
            Prepare(on, text.Text);
    }

    private static IEnumerable<DependencyObject> Above(DependencyObject at)
    {
        for (var next = at; next is not null; next = VisualTreeHelper.GetParent(next))
            yield return next;
    }

    private static bool IsCut(TextBlock text)
    {
        if (text.Text == "")
            return false;
        if (text.IsTextTrimmed || text.TextWrapping != TextWrapping.NoWrap)
            return text.IsTextTrimmed;
        // Cut off without "…", as in a box to choose from.
        var all = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily, FontWeight = text.FontWeight, FontStyle = text.FontStyle };
        all.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return all.DesiredSize.Width > LayoutInformation.GetLayoutSlot(text).Width + 1;
    }

    private static void Prepare(FrameworkElement on, string text)
    {
        (_over, _text) = (on, text);
        _tip = new ToolTip { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, Placement = PlacementMode.Bottom };
        ToolTipService.SetToolTip(on, _tip);
        on.PointerExited += OnLeft;
        on.Unloaded += OnGone;
        if (_soon is null)
        {
            _soon = on.DispatcherQueue.CreateTimer();
            (_soon.Interval, _soon.IsRepeating) = (TimeSpan.FromMilliseconds(500), false);
            _soon.Tick += (_, _) => Problems.Guard(Open);
        }
        _soon.Start();
    }

    // The mouse is on it already, so Windows doesn't open it by itself.
    private static void Open()
    {
        if (_tip is not null && _over is { IsLoaded: true })
            _tip.IsOpen = true;
    }

    private static void OnLeft(object sender, PointerRoutedEventArgs e) => Close();

    private static void OnGone(object sender, RoutedEventArgs e) => Close();

    // Taken away again, as a line of a list is used for another text later.
    private static void Close()
    {
        _soon?.Stop();
        if (_over is null)
            return;
        _over.PointerExited -= OnLeft;
        _over.Unloaded -= OnGone;
        if (_tip is not null)
            _tip.IsOpen = false;
        // Not one that the line got of its own since, as when it shows another payment now.
        if (ReferenceEquals(ToolTipService.GetToolTip(_over), _tip))
            ToolTipService.SetToolTip(_over, null);
        (_over, _tip) = (null, null);
    }

#if DEBUG
    /// <summary>As if the mouse were on that text.</summary>
    internal static string Debug(TextBlock text)
    {
        var box = Above(text).OfType<ComboBox>().FirstOrDefault();
        FrameworkElement on = box ?? (FrameworkElement)text;
        Close();
        if (!IsCut(text) || Above(on).Any(o => ToolTipService.GetToolTip(o) is not null))
            return "no";
        Prepare(on, text.Text);
        Open();
        return "yes";
    }
#endif
}
