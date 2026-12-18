using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace FinanceTracker.App.Controls;

/// <summary>
/// A striped bar: the part of some spending that belongs to events. Drawn as lines, since a repeating gradient
/// came out with grey patches around it in pictures taken of the page.
/// </summary>
public sealed partial class HatchedBar : UserControl
{
    private const double Apart = 6;
    private readonly Rectangle _ground = new();
    private readonly Path _stripes = new();

    public HatchedBar()
    {
        IsTabStop = false;
        Content = new Grid { Children = { _ground, _stripes } };
        IsEvent = true;
        SizeChanged += (_, e) => Draw(e.NewSize);
    }

    /// <summary>In the accent colour. Otherwise in the grey of spending.</summary>
    public bool IsEvent
    {
        get;
        set
        {
            field = value;
            _ground.Style = Ui.Style(value ? "EventGroundStyle" : "SpendGroundStyle");
            _stripes.Style = Ui.Style(value ? "EventStripesStyle" : "SpendStripesStyle");
        }
    }

    private void Draw(Size size)
    {
        var lines = new GeometryGroup();
        for (var x = -size.Height; x < size.Width + size.Height; x += Apart)
            lines.Children.Add(new LineGeometry { StartPoint = new Point(x, size.Height), EndPoint = new Point(x + size.Height, 0) });
        _stripes.Data = lines;
        // The lines go past the sides, and must not make the bar wider.
        ((Grid)Content).Clip = new RectangleGeometry { Rect = new Rect(0, 0, size.Width, size.Height) };
    }

    // However far the lines go: the bar is as large as the room it gets.
    protected override Size MeasureOverride(Size availableSize)
    {
        base.MeasureOverride(availableSize);
        return new Size(0, 0);
    }
}
