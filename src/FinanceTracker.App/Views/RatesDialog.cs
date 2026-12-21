using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>
/// Gets the exchange rates that payments in other currencies need. It goes to the internet only when the user presses Download,
/// and the file is the same for everybody, so nothing about them is in the request.
/// </summary>
internal static class RatesDialog
{
    // Many times the size it has today.
    private const long LargestDownload = 20_000_000;

    private static Workspace Data => AppServices.Workspace;

    /// <summary>What is counted, in one line for Settings.</summary>
    public static string Status()
    {
        var (converted, without) = (Data.CountedRows.Count(r => r.Converted is not null), Data.WithoutRate.Count);
        return converted + without == 0 ? $"All your payments are in {Data.BaseCurrency}."
            : string.Join(" ", new[]
            {
                converted == 0 ? "" : $"{Count(converted)} in another currency {(converted == 1 ? "is" : "are")} converted to {Data.BaseCurrency}, at the bank's own rate or that of the European Central Bank.",
                without == 0 ? "" : $"{Count(without)} {(without == 1 ? "is" : "are")} left out of your totals, as there is no rate for {(without == 1 ? "it" : "them")} yet.",
            }.Where(t => t != ""));
    }

    private static string Count(int payments) => payments == 1 ? "1 payment" : $"{payments:N0} payments";

    public static async Task ShowAsync()
    {
        var missing = Data.WithoutRate;
        var content = new StackPanel { Spacing = 12, MaxWidth = 460 };
        content.Children.Add(Ui.Text(missing.Count == 0 ? "Every payment in another currency has a rate already. You can get them again, in case newer ones are out."
            : $"{Count(missing.Count)} in {string.Join(" and ", missing.Select(r => r.Tx.Currency).Distinct().Order(StringComparer.Ordinal))} {(missing.Count == 1 ? "isn't" : "aren't")} in your totals yet. With exchange rates {(missing.Count == 1 ? "it counts" : "they count")} in {Data.BaseCurrency}, each at the rate of its own day. Where your bank says what a payment was worth, that is used instead."));
        content.Children.Add(Ui.Text("The rates are a public file of the European Central Bank, about 0.6 MB. The app downloads it only when you press Download, and nothing about you or your payments is sent.", "MutedCaptionStyle"));
        var byHand = new StackPanel();
        byHand.Children.Add(Ui.Text("Or download it yourself and choose the file here:", "MutedCaptionStyle"));
        byHand.Children.Add(new TextBox { Text = EcbRates.Address, IsReadOnly = true, FontSize = 12, Margin = new(0, 4, 0, 0) });
        AutomationProperties.SetName(byHand.Children[1], "Address of the file");
        content.Children.Add(byHand);
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Ui.Show(false) };
        AutomationProperties.SetName(progress, "Downloading");
        var problem = Ui.Text("", "BodyTextBlockStyle");
        problem.Visibility = Ui.Show(false);
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
        content.Children.Add(progress);
        content.Children.Add(problem);

        var dialog = Ui.Dialog("Exchange rates", content, "Download");
        dialog.SecondaryButtonText = "Choose a file…";
        using var closed = new CancellationTokenSource();
        EcbRates? rates = null;

        void Fail(string text)
        {
            problem.Visibility = Ui.Show(true);
            SharingDialogs.Say(problem, text);
        }

        async Task Get(ContentDialogButtonClickEventArgs args, Func<Task<EcbRates?>> from)
        {
            // Stays open until there are rates, so that a failed download can be tried again.
            args.Cancel = true;
            (dialog.IsPrimaryButtonEnabled, dialog.IsSecondaryButtonEnabled) = (false, false);
            // Emptied too, so that the same problem a second time is read out again.
            (problem.Text, problem.Visibility) = ("", Ui.Show(false));
            try
            {
                rates = await from();
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Fail("The download didn't work. Check your internet connection and try again.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Fail("That isn't the file with the rates, or it can't be read. It is called eurofxref-hist, as a ZIP or a CSV file.");
            }
            finally
            {
                progress.Visibility = Ui.Show(false);
                (dialog.IsPrimaryButtonEnabled, dialog.IsSecondaryButtonEnabled) = (true, true);
            }
            if (rates is not null)
                dialog.Hide();
        }
        dialog.PrimaryButtonClick += async (_, args) => await Get(args, async () =>
        {
            progress.Visibility = Ui.Show(true);
            return await DownloadAsync(closed.Token);
        });
        dialog.SecondaryButtonClick += async (_, args) => await Get(args, async () =>
            await Pickers.OpenFilesAsync(".zip", ".csv") is [var path, ..] ? await Task.Run(() => EcbRates.Read(path)) : null);

        await Ui.ShowAsync(dialog);
        closed.Cancel();
        if (rates is null)
            return;
        Data.UseRates(rates);
        await Ui.MessageAsync("Exchange rates", Result(missing.Count, rates));
    }

    private static string Result(int before, EcbRates rates)
    {
        var left = Data.WithoutRate;
        var counted = before - left.Count;
        var text = counted > 0 ? $"{Count(counted)} more {(counted == 1 ? "counts" : "count")} in your totals now, in {Data.BaseCurrency}. The original amount stays on {(counted == 1 ? "it" : "each of them")}." : left.Count == 0 ? "The rates are up to date." : "";
        if (left.Count == 0)
            return text;
        // Either the bank doesn't quote the currency, or the payment is from after or before what the file has.
        var isOutside = left.All(r => r.Tx.Date > rates.Last || r.Tx.Date < rates.First);
        return $"{text} {Count(left.Count)} still {(left.Count == 1 ? "has" : "have")} no rate and {(left.Count == 1 ? "stays" : "stay")} out of the totals: "
            .TrimStart() + (isOutside ? $"the file has rates up to {EventText.LongDate(rates.Last)}." : $"the European Central Bank has none for {string.Join(" and ", left.Select(r => r.Tx.Currency).Distinct().Order(StringComparer.Ordinal))} on {(left.Count == 1 ? "that day" : "those days")}.");
    }

    internal static async Task<EcbRates> DownloadAsync(CancellationToken cancel)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = LargestDownload };
        var file = await client.GetByteArrayAsync(EcbRates.Address, cancel);
        return await Task.Run(() => EcbRates.Read(new MemoryStream(file)), cancel);
    }
}
