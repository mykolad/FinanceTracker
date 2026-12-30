using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FinanceTracker.App.Controls;

/// <summary>What can be done with the rows the picker is opened for.</summary>
/// <param name="Add">With the event that was picked.</param>
/// <param name="Create">With the name that was typed, or null to make it on a page of its own.</param>
/// <param name="HasPage">Whether that page can be opened. It can't from a dialog, which would have to close with changes that aren't saved.</param>
internal sealed record EventChoices(Action<string> Add, Action<string?> Create, Action<string> TakeOut, bool HasPage = true);

/// <summary>The list of events behind "Add to event…", the one nearest in time first.</summary>
internal static class EventPicker
{
    public static void Show(FrameworkElement anchor, IReadOnlyList<LedgerRow> rows, EventChoices choices)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        var (content, search) = Content(rows, choices, flyout.Hide);
        flyout.Content = content;
        WholeText.Follow(content);
        flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor);
    }

    internal static (FrameworkElement Content, TextBox Search) Content(IReadOnlyList<LedgerRow> rows, EventChoices choices, Action close)
    {
        var events = EventSummary.All(AppServices.Workspace);
        var current = rows.SelectMany(r => r.EventIds).Distinct().ToList();
        var isMoving = rows.Count > 0 && rows.All(r => r.EventIds.Count > 0);
        // Not one that all of it is in already. A split can have lines in it and lines in none.
        var parts = rows.SelectMany(r => r.Parts).Where(p => p.SectionId != CategoryTree.Transfers).ToList();
        var others = events.Where(e => !parts.All(p => p.EventId == e.Event.Id)).ToList();
        var closest = EventSummary.Closest(others, rows);
        var count = rows.Count;
        var them = count switch { 1 => "this row", 2 => "both rows", _ => $"all {count:N0} rows" };

        var search = new TextBox { PlaceholderText = "Find or add an event" };
        ClearButton.Keep(search);
        AutomationProperties.SetName(search, "Find or add an event");
        var list = new StackPanel { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        var create = new HyperlinkButton { Style = Ui.Style("LinkStyle") };
        create.Click += (_, _) => Run(() => choices.Create(TypedNow() is "" ? null : TypedNow()));
        var foot = new StackPanel { Children = { create } };
        if (isMoving && current is [var only])
        {
            var name = AppServices.Workspace.Events.Find(only)!.Name;
            var takeOut = new HyperlinkButton { Content = $"Take {(count == 1 ? "it" : count == 2 ? "both" : $"all {count:N0}")} out of {name}", Style = Ui.Style("LinkStyle") };
            takeOut.Click += (_, _) => Run(() => choices.TakeOut(only));
            foot.Children.Insert(0, takeOut);
        }

        search.TextChanged += (_, _) => Fill();
        search.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down && list.Children.OfType<Button>().FirstOrDefault() is { } first)
            {
                first.Focus(FocusState.Keyboard);
                e.Handled = true;
            }
            if (e.Key != VirtualKey.Enter)
                return;
            e.Handled = true;
            // The only match, or a new one when there is none.
            if (Matches() is [var match])
                Run(() => choices.Add(match.Event.Id));
            else if (TypedNow() != "" && Matches().Count == 0 && create.IsEnabled)
                Run(() => choices.Create(TypedNow()));
        };
        Fill();
        return (new StackPanel
        {
            Width = 320,
            Spacing = 6,
            Children =
            {
                Ui.Text(isMoving ? $"Move {them} to another event" : $"Add {Ui.Rows(count)} to an event", "BodyStrongTextBlockStyle"),
                search, new ScrollViewer { Content = list, MaxHeight = 320 }, foot,
            },
        }, search);

        string TypedNow() => search.Text.Trim();

        void Run(Action action)
        {
            close();
            action();
        }

        List<EventSummary> Matches() => others.Where(e => e.Event.Name.Contains(TypedNow(), StringComparison.CurrentCultureIgnoreCase)).ToList();

        void Fill()
        {
            list.Children.Clear();
            var matches = Matches();
            if (closest is not null && matches.Contains(closest))
            {
                list.Children.Add(Head("Closest in time"));
                list.Children.Add(Item(closest, $"{EventText.Span(closest)} · {EventText.Payments(closest.Payments.Count)} · {EventText.Total(closest)}"));
                matches.Remove(closest);
                if (matches.Count > 0)
                    list.Children.Add(Head("Other events"));
            }
            foreach (var other in matches)
                list.Children.Add(Item(other, EventText.Span(other)));
            var rowsText = count == 1 ? "this row" : $"these {count:N0} rows";
            create.Content = TypedNow() == "" ? $"+ New event with {rowsText}" : $"+ Create “{TypedNow()}” with {rowsText}";
            create.Visibility = Ui.Show(choices.HasPage || TypedNow() != "");
            create.IsEnabled = TypedNow() == "" || AppServices.Workspace.Events.NameProblem(TypedNow()) is null;
        }

        static TextBlock Head(string text) => new() { Text = text, Style = Ui.Style("MutedCaptionStyle"), Margin = new Thickness(4, 6, 0, 2) };

        Button Item(EventSummary summary, string detail)
        {
            var name = Ui.Text(summary.Event.Name, summary == closest ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle");
            (name.TextWrapping, name.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
            var item = new Button
            {
                Style = Ui.Style("ChartColumnStyle"),
                Padding = new Thickness(8, 6, 8, 6),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel { Children = { name, Ui.Text(detail, "MutedCaptionStyle") } },
            };
            AutomationProperties.SetName(item, $"{summary.Event.Name}, {detail}");
            item.Click += (_, _) => Run(() => choices.Add(summary.Event.Id));
            return item;
        }
    }
}
