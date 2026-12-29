using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Reporting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace FinanceTracker.App.Views;

internal static class ProblemDialogs
{
    /// <summary>Shows all that a report holds, for the user to change and to send from their own email.</summary>
    /// <returns>Whether the report was taken along.</returns>
    public static async Task<bool> ReportAsync()
    {
        var what = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 72 };
        var details = new TextBox
        {
            // Before the text: until then the box takes one line only.
            AcceptsReturn = true,
            Text = await Problems.ReportAsync(),
            TextWrapping = TextWrapping.NoWrap,
            Height = 220,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            IsSpellCheckEnabled = false,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(details, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(details, ScrollBarVisibility.Auto);
        var next = $"An email to {Problems.Address} opens with this in it, for you to send. If it is too long for that, the email has the main part, and you can paste the rest, as all of it is copied too. Nothing is sent by itself.";
        var dialog = Ui.Dialog("Report a problem", new StackPanel
        {
            Spacing = 12,
            Width = 480,
            Children =
            {
                Ui.Labelled("What went wrong? A bad AI suggestion counts too. (optional)", what),
                Ui.Labelled("What goes with it", details),
                Ui.Text("That is all of it, and you can change it. It has the versions, your graphics card, the pages and buttons used and where in the app an error was. It has no transactions, names or amounts.", "MutedCaptionStyle"),
                Ui.Text(next, "MutedCaptionStyle"),
            },
        }, "Copy and open email");
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return false;
#if DEBUG
        // The clipboard and the email app are the user's.
        if (ClickTest.IsRunning)
            return true;
#endif

        var copy = new DataPackage();
        // A text box ends its lines with a carriage return alone.
        copy.SetText($"{what.Text}\n\n{details.Text}".Trim().ReplaceLineEndings());
        Clipboard.SetContent(copy);
        // Stays when the app is closed.
        Clipboard.Flush();
        Problems.Log.Forget();
        var email = ProblemEmail.Link(Problems.Address, $"{AppServices.Name}: a problem", what.Text, details.Text);
        if (!await Launcher.LaunchUriAsync(new Uri(email)))
            await Ui.MessageAsync("No email app opened", $"The report is copied. Paste it into an email to {Problems.Address}.");
        return true;
    }
}
