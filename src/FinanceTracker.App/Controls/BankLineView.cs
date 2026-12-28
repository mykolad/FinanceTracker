using FinanceTracker.App.Services;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace FinanceTracker.App.Controls;

/// <summary>A payment as it is in the bank's file: each column with its name, or an XML entry with its parts in colours. The text itself is one click away.</summary>
public sealed partial class BankLineView : StackPanel
{
    public BankLineView(Transaction tx)
    {
        Spacing = 8;
        var columns = BankLine.Columns(tx, AppServices.Workspace.Formats.Values);
        var xml = BankLine.Xml(tx.RawLine);
        FrameworkElement readable = columns is not null ? Table(columns) : xml is not null ? Boxed(Coloured(xml)) : Boxed(Plain(tx.RawLine));
        FrameworkElement? original = null;

        var where = Ui.Text($"{tx.SourceFile}, {(tx.IsXml ? "entry" : "line")} {tx.SourceLine}", "MutedCaptionStyle");
        where.VerticalAlignment = VerticalAlignment.Center;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        Grid.SetColumn(actions, 1);
        if (columns is not null || xml is not null)
        {
            var change = new HyperlinkButton { Content = "Show as in the file", FontSize = 12, Style = Ui.Style("LinkStyle") };
            change.Click += (_, _) =>
            {
                if (original is null)
                    Children.Add(original = Boxed(Plain(tx.RawLine)));
                else
                    original.Visibility = Ui.Show(original.Visibility == Visibility.Collapsed);
                var isOriginal = original.Visibility == Visibility.Visible;
                readable.Visibility = Ui.Show(!isOriginal);
                change.Content = isOriginal ? columns is null ? "Show in colours" : "Show as a table" : "Show as in the file";
            };
            actions.Children.Add(change);
        }
        var copy = new HyperlinkButton { Content = "Copy", FontSize = 12, Style = Ui.Style("LinkStyle") };
        AutomationProperties.SetName(copy, "Copy the text as it is in the file");
        ToolTipService.SetToolTip(copy, "Copies the text as it is in the file");
        copy.Click += (_, _) =>
        {
            Ui.Copy(tx.RawLine);
            copy.Content = "Copied";
        };
        actions.Children.Add(copy);
        Children.Add(new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { where, actions } });
        Children.Add(readable);
    }

    private static Border Boxed(UIElement content) => new() { Style = Ui.Style("MonoBoxStyle"), Child = content };

    private static TextBlock Plain(string text) => new() { Text = text, Style = Ui.Style("MonoStyle"), TextWrapping = TextWrapping.Wrap };

    /// <summary>The columns that have something, and the names of the others in one line: Wise has over thirty, and most are empty.</summary>
    private static Border Table(IReadOnlyList<(string Name, string Value)> columns)
    {
        var table = new Grid { ColumnSpacing = 16, RowSpacing = 4, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(190) }, new ColumnDefinition() } };
        void Line(FrameworkElement name, FrameworkElement value)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            foreach (var cell in new[] { name, value })
            {
                Grid.SetRow(cell, table.RowDefinitions.Count - 1);
                table.Children.Add(cell);
            }
            Grid.SetColumn(value, 1);
        }
        foreach (var (name, value) in columns.Where(c => c.Value != ""))
        {
            var text = Plain(value);
            AutomationProperties.SetName(text, $"{name}: {value}");
            Line(Ui.Text(name, "MutedCaptionStyle"), text);
        }
        if (columns.Where(c => c.Value == "").Select(c => c.Name).ToList() is { Count: > 0 } empty)
            Line(Ui.Text("Empty", "MutedCaptionStyle"), Ui.Text(string.Join(", ", empty), "MutedCaptionStyle"));
        return Boxed(table);
    }

    private static TextBlock Coloured(IReadOnlyList<XmlPart> parts)
    {
        var text = Plain("");
        // With high contrast the user has chosen the colours.
        var hasColours = !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var isDark = App.MainWindow.Root.ActualTheme == ElementTheme.Dark;
        var brushes = new Dictionary<XmlPartKind, Brush>
        {
            [XmlPartKind.Mark] = Brush(isDark ? 0x9A9A9Au : 0x6B6B6B),
            [XmlPartKind.Name] = Brush(isDark ? 0x6CB6FFu : 0x0B5CAD),
            [XmlPartKind.Attribute] = Brush(isDark ? 0x7FD1C7u : 0x00695C),
            [XmlPartKind.Value] = Brush(isDark ? 0xF0B08Cu : 0x9A3412),
        };
        foreach (var part in parts)
        {
            var run = new Run { Text = part.Text };
            if (hasColours)
                run.Foreground = brushes[part.Kind];
            text.Inlines.Add(run);
        }
        return text;
    }

    private static SolidColorBrush Brush(uint rgb) => new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
}
