using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FinanceTracker.App.Controls;

/// <summary>
/// Keeps the X in a search box for as long as there is something in it. Windows shows it only while the cursor is there, though the list is
/// still cut down to what was typed. Every AutoSuggestBox with a search icon has it by its style, a TextBox by <see cref="Keep"/>.
/// </summary>
public static class ClearButton
{
    public static readonly DependencyProperty IsKeptProperty =
        DependencyProperty.RegisterAttached("IsKept", typeof(bool), typeof(ClearButton), new PropertyMetadata(false, OnIsKeptChanged));

    public static bool GetIsKept(DependencyObject box) => (bool)box.GetValue(IsKeptProperty);

    public static void SetIsKept(DependencyObject box, bool value) => box.SetValue(IsKeptProperty, value);

    private static void OnIsKeptChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is AutoSuggestBox box && e.NewValue is true)
            box.Loaded += OnLoaded;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var box = (AutoSuggestBox)sender;
        if (box.QueryIcon is null || Inside<TextBox>(box, _ => true) is not { } text)
            return;
        // Once, also when it is shown again.
        box.Loaded -= OnLoaded;
        Keep(text);
    }

    public static void Keep(TextBox box)
    {
        Button? known = null;
        void Show()
        {
            if (Inside<Button>(box, b => b.Name == "DeleteButton") is not { } clear)
                return;
            // The box hides it again on many occasions, such as when the mouse comes over it. It does so by going back to what the button is
            // without the box's own state, so that is what is set here.
            clear.Visibility = box.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            if (known == clear)
                return;
            known = clear;
            // Without the cursor in the box, it doesn't clear itself.
            clear.Click += (_, _) =>
            {
                box.Text = "";
                box.Focus(FocusState.Programmatic);
            };
        }
        box.TextChanged += (_, _) => Show();
        box.Loaded += (_, _) => Show();
        Show();
    }

    private static T? Inside<T>(DependencyObject at, Func<T, bool> isIt) where T : class => at is T found && isIt(found) ? found
        : Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(at)).Select(i => Inside(VisualTreeHelper.GetChild(at, i), isIt)).FirstOrDefault(b => b is not null);
}
