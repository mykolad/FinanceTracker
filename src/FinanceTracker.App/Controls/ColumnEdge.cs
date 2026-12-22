using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FinanceTracker.App.Controls;

/// <summary>The edge of a column in a list's header, to drag or to move with the arrow keys.</summary>
public sealed partial class ColumnEdge : UserControl
{
    private const double KeyStep = 16;
    private double _from;
    private bool _isHeld, _isMoved;

    public ColumnEdge()
    {
        Width = 12;
        // Over the gap of 8 in front of the column it stands in.
        Margin = new Thickness(-10, 0, 0, 0);
        HorizontalAlignment = HorizontalAlignment.Left;
        IsTabStop = UseSystemFocusVisuals = true;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        // Without a background it could only be caught on the line itself.
        Content = new Grid
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Children = { new Border { Style = Ui.Style("ColumnEdgeStyle") } },
        };
        ToolTipService.SetToolTip(this, "Drag to change the width. Double-click for the usual width.");
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer))
                return;
            (_isHeld, _isMoved, _from) = (true, false, At(e));
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            // A click that shakes a little is no drag.
            if (!_isHeld || (!_isMoved && Math.Abs(At(e) - _from) < 3))
                return;
            if (!_isMoved)
                Started?.Invoke(this, EventArgs.Empty);
            _isMoved = true;
            Moved?.Invoke(this, At(e) - _from);
        };
        PointerReleased += (_, e) => ReleasePointerCapture(e.Pointer);
        PointerCaptureLost += (_, _) =>
        {
            if (_isHeld && _isMoved)
                Ended?.Invoke(this, EventArgs.Empty);
            _isHeld = false;
        };
        DoubleTapped += (_, _) => Reset?.Invoke(this, EventArgs.Empty);
        KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right))
                return;
            Started?.Invoke(this, EventArgs.Empty);
            Moved?.Invoke(this, e.Key == VirtualKey.Left ? -KeyStep : KeyStep);
            Ended?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        };
    }

    public event EventHandler? Started;

    /// <summary>How far to the right it is from where it started.</summary>
    public event EventHandler<double>? Moved;
    public event EventHandler? Ended;
    public event EventHandler? Reset;

    // In the window, as the edge itself moves along.
    private static double At(PointerRoutedEventArgs e) => e.GetCurrentPoint(null).Position.X;
}
