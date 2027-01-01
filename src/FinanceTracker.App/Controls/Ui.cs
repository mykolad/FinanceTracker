using System.Runtime.CompilerServices;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace FinanceTracker.App.Controls;

/// <summary>Shorthand for the parts of the interface built in code, mostly dialogs.</summary>
internal static class Ui
{
    /// <summary>
    /// Saves what was typed in a box when the user leaves it. Not when all the data was replaced meanwhile, as by a reset on another device: leaving the
    /// page would put what was typed before into the new data.
    /// </summary>
    /// <param name="forget">Shows what is stored instead, for a box that stays on screen.</param>
    public static void SaveOnLeave(this TextBox box, Action save, Action? forget = null)
    {
        var generation = AppServices.Workspace.Generation;
        box.GotFocus += (_, _) => generation = AppServices.Workspace.Generation;
        box.LostFocus += (_, _) => (generation == AppServices.Workspace.Generation ? save : forget)?.Invoke();
    }

    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    /// <summary>Windows is set to show text a good deal larger. What has no room for that shows less, not smaller.</summary>
    public static bool IsLargeText =>
#if DEBUG
        Environment.GetEnvironmentVariable("FINANCETRACKER_LARGE_TEXT") == "1" ||
#endif
        new Windows.UI.ViewManagement.UISettings().TextScaleFactor >= 1.4;

    /// <summary>
    /// Fills a list. Windows can report typing, or anything else, in the middle of laying the same list out, and changing it is an error then.
    /// So that waits until the layout is over, and only the newest rows count.
    /// </summary>
    public static void SetItems(this ItemsRepeater list, object items, int tries = 10)
    {
        list.Tag = items;
        try
        {
            list.ItemsSource = items;
        }
        catch (System.Runtime.InteropServices.COMException) when (tries > 0)
        {
            list.DispatcherQueue.Later(() =>
            {
                if (list.IsStillShown() && ReferenceEquals(list.Tag, items))
                    list.SetItems(items, tries - 1);
            }, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
        }
    }

    /// <summary>
    /// Whether a page is still on screen, for events that can arrive after it was left. By then its Windows side can be
    /// gone altogether, and asking IsLoaded is an error of its own.
    /// </summary>
    public static bool IsStillShown(this FrameworkElement page)
    {
        try
        {
            return page.IsLoaded;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public static Visibility Show(bool isShown) => isShown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>For a category's icon. An icon looks in its own font only, and that of Windows' icons has neither emoji nor those drawn for this app.</summary>
    public static FontFamily IconFont(string icon) =>
        CategoryIcons.IsDrawn(icon) ? new FontFamily("ms-appx:///Assets/CategoryIcons.ttf#Offworld Category Icons")
        : CategoryIcons.EmojiIn(icon) is null ? (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"] : new FontFamily("Segoe UI Emoji");

    /// <summary>The small icon of a category. It says nothing that the name beside it doesn't.</summary>
    public static FontIcon CategoryIcon(string? id, double size = 14)
    {
        var icon = new FontIcon { FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        icon.SetCategory(id);
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return icon;
    }

    public static void SetCategory(this FontIcon icon, string? id)
    {
        icon.SetIcon(CategoryIcons.Of(AppServices.Workspace.Tree, id));
        icon.Visibility = Show(icon.Glyph != "");
    }

    public static void SetIcon(this FontIcon icon, string glyph) => (icon.FontFamily, icon.Glyph) = (IconFont(glyph), glyph);

    public static TextBlock Text(string text, string style = "BodyTextBlockStyle") => new() { Text = text, Style = Style(style), TextWrapping = TextWrapping.Wrap };

    /// <summary>A control under its label.</summary>
    public static StackPanel Labelled(string label, FrameworkElement control)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, label);
        return new StackPanel { Spacing = 4, Children = { Text(label, "MutedCaptionStyle"), control } };
    }

    /// <summary>A line of a file with one part of it underlined and red.</summary>
    public static void MarkBad(TextBlock block, string line, string bad)
    {
        block.Inlines.Clear();
        var at = bad == "" ? -1 : line.IndexOf(bad, StringComparison.Ordinal);
        if (at < 0)
        {
            block.Inlines.Add(new Run { Text = line });
            return;
        }
        block.Inlines.Add(new Run { Text = line[..at] });
        block.Inlines.Add(new Run
        {
            Text = bad,
            TextDecorations = Windows.UI.Text.TextDecorations.Underline,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
        });
        block.Inlines.Add(new Run { Text = line[(at + bad.Length)..] });
    }

    /// <summary>Whether a double click was on a button in a row. The first of the two clicks has pressed it already, and it has its own to show.</summary>
    public static bool IsOnButton(object row, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is not null && !ReferenceEquals(at, row); at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at))
        {
            if (at is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)
                return true;
        }
        return false;
    }

    private static ContentDialog? _open;

    public static bool IsDialogOpen => _open is not null;

    /// <summary>Shows a dialog, or returns None when one is already open: WinUI can show only one.</summary>
    /// <param name="file">With the next one, what a report about a problem calls it. Its title can have names in it.</param>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
    {
        if (_open is not null)
            return ContentDialogResult.None;
        _open = dialog;
        WholeText.Follow(dialog);
        dialog.XamlRoot = App.MainWindow.Root.XamlRoot;
        dialog.RequestedTheme = App.MainWindow.Root.ActualTheme;
        var name = $"{Path.GetFileNameWithoutExtension(file)}.{member}";
        Problems.Log.Note($"Dialog {name}");
        try
        {
            var result = await dialog.ShowAsync();
            Problems.Log.Note($"Dialog {name} closed: {result}");
            return result;
        }
        finally
        {
            _open = null;
        }
    }

    public static ContentDialog Dialog(string title, object content, string? primary = null, string close = "Cancel") => new()
    {
        Title = title,
        Content = content,
        PrimaryButtonText = primary ?? "",
        CloseButtonText = close,
        DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
        Style = Style("DefaultContentDialogStyle"),
    };

    public static Task MessageAsync(string title, string text) => ShowAsync(Dialog(title, Text(text), close: "Close"));

    public static void Copy(string text)
    {
#if DEBUG
        // The clipboard is the user's.
        if (Services.ClickTest.IsRunning)
            return;
#endif
        var copy = new Windows.ApplicationModel.DataTransfer.DataPackage();
        copy.SetText(text.ReplaceLineEndings());
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(copy);
        // Stays when the app is closed.
        Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
    }

    public static string Rows(int count) => count == 1 ? "1 row" : $"{count:N0} rows";

    public static string Transfers(int count) => count == 1 ? "1 transfer" : $"{count:N0} transfers";

    /// <summary>"35 transactions and 1 transfer".</summary>
    public static string Transactions(int count, int transfers) => transfers == 0 ? Transactions(count) : count == 0 ? Transfers(transfers) : $"{Transactions(count)} and {Transfers(transfers)}";

    public static string Transactions(int count) => count == 1 ? "1 transaction" : $"{count:N0} transactions";

    public static string Rules(int count) => count == 1 ? "1 rule" : $"{count:N0} rules";

    /// <summary>"3 Nov".</summary>
    public static string ShortDate(DateOnly date) => date.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
}
