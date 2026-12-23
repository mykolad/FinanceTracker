using FinanceTracker.App.Services;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>Says what was just done, with Undo and sometimes the next step. Takes no room while it has nothing to say.</summary>
public sealed partial class DoneBar : UserControl
{
    private readonly InfoBar _bar = new() { Severity = InfoBarSeverity.Success };

    // At the end of the line when it is the only button, and below the text next to another.
    private readonly Button _undoInLine = new() { Content = "Undo" }, _undo = new() { Content = "Undo" };
    private readonly StackPanel _buttons;
    private readonly Button _next = new(), _also = new(), _more = new();
    private UndoStep? _step;
    private Action? _then, _thenAlso, _thenMore, _afterUndo;

    public DoneBar()
    {
        IsTabStop = false;
        Content = _bar;
        Visibility = Visibility.Collapsed;
        _buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12), Children = { _undo, _next, _also, _more } };
        _bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => Visibility = Ui.Show(_bar.IsOpen));
        _undo.Click += (_, _) => Undo();
        _undoInLine.Click += (_, _) => Undo();
        _next.Click += (_, _) => _then?.Invoke();
        _also.Click += (_, _) => _thenAlso?.Invoke();
        _more.Click += (_, _) => _thenMore?.Invoke();
        Loaded += (_, _) =>
        {
            Forget();
            AppServices.Workspace.Undone += OnUndone;
            AppServices.Workspace.Expired += OnExpired;
        };
        Unloaded += (_, _) => Forget();

        void Forget()
        {
            AppServices.Workspace.Undone -= OnUndone;
            AppServices.Workspace.Expired -= OnExpired;
        }
    }

    private void Undo()
    {
        if (_step is { } step)
            App.MainWindow.TakeBack(step);
    }

    private void OnExpired(UndoStep step)
    {
        if (step == _step)
            Close();
    }

    // By the button here or the one at the top of the window.
    private void OnUndone(UndoStep step)
    {
        if (step != _step)
            return;
        var after = _afterUndo;
        Close();
        after?.Invoke();
    }

    /// <param name="next">The button after Undo, and what it does.</param>
    /// <param name="afterUndo">When taking it back changes more than the data, such as the page to be on.</param>
    /// <param name="also">One more button, for when there is a next already.</param>
    /// <param name="more">And one after that.</param>
    internal void Say(string text, UndoStep undo, (string Label, Action Run)? next = null, Action? afterUndo = null, (string Label, Action Run)? also = null, (string Label, Action Run)? more = null)
    {
        (_step, _then, _thenAlso, _thenMore, _afterUndo) = (undo, next?.Run, also?.Run, more?.Run, afterUndo);
        _bar.Message = text;
        AppServices.Workspace.Describe(undo, text);
        _next.Content = next?.Label;
        _also.Content = also?.Label;
        _also.Visibility = Ui.Show(also is not null);
        _more.Content = more?.Label;
        _more.Visibility = Ui.Show(more is not null);
        _bar.ActionButton = next is null ? _undoInLine : null;
        _bar.Content = next is null ? null : _buttons;
        _bar.IsOpen = true;
    }

    internal void Close()
    {
        (_step, _then, _thenAlso, _thenMore, _afterUndo) = (null, null, null, null, null);
        _bar.IsOpen = false;
    }

#if DEBUG
    internal string Text => _bar.IsOpen ? _bar.Message : "";
    internal UndoStep? Step => _step;
    internal void PressNext() => _then?.Invoke();
#endif
}
