using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>Shared and Private next to each other, with the kinds of shared behind an arrow, as on a row in Transactions. For a dialog.</summary>
internal sealed class TagButtons
{
    private static Sharing Sharing => AppServices.Workspace.Sharing;

    private readonly TagLabel _label = new() { Shared = Tags.Shared, FontSize = 13, TextRoom = 160 };
    private readonly RadioButton _shared, _private;
    private readonly Button _arrow;
    private string? _kindId;
    private DateOnly? _date;
    private bool _isShowing;

    public TagButtons()
    {
        // Each has a group of its own, as a dialog can make new ones while the old ones are still there.
        var group = Guid.NewGuid().ToString("N");
        _shared = new RadioButton { Style = Ui.Style("SegmentStyle"), GroupName = group, Content = _label, Padding = new Thickness(12, 4, 12, 4) };
        _private = new RadioButton { Style = Ui.Style("SegmentStyle"), GroupName = group, Content = new TagLabel { Text = Tags.Private, FontSize = 13 }, Padding = new Thickness(12, 4, 12, 4) };
        _arrow = new Button { Style = Ui.Style("IconButtonStyle"), Width = 24, MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Stretch, Content = new FontIcon { Glyph = "\uE70D", FontSize = 8 } };
        AutomationProperties.SetName(_private, Tags.Private);
        ToolTipService.SetToolTip(_private, "Private: it is only yours");
        AutomationProperties.SetName(_arrow, "Kind of shared");
        ToolTipService.SetToolTip(_arrow, "Choose how it is shared, or that it is for your partner alone");
        // Not Click: a screen reader selects without one.
        _shared.Checked += (_, _) => Pick(Tags.Shared, null);
        _private.Checked += (_, _) => Pick(Tags.Private, null);
        _arrow.Click += (_, _) => RowChanges.KindMenu(_kindId, _date, kind => Pick(Tags.Shared, kind)).ShowAt(_arrow);
        View = new Border { Style = Ui.Style("SegmentTrackStyle"), VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _shared, _arrow, _private } } };
    }

    public FrameworkElement View { get; }

    /// <summary>What has the cursor after a choice.</summary>
    public Control Chosen => _private.IsChecked == true ? _private : _shared;

    /// <summary>The user chose a tag, or a kind of shared from the list.</summary>
    public event Action<string, string?>? Picked;

    private void Pick(string tag, string? kindId)
    {
        if (!_isShowing)
            Picked?.Invoke(tag, kindId);
    }

    /// <param name="date">Of the payment, as the ratios go by it.</param>
    /// <param name="hasKinds">Only spending is divided, so only there a kind can be chosen.</param>
    public void Show(string? tag, string? kindId, DateOnly? date, bool hasKinds)
    {
        (_kindId, _date) = (tag == Tags.Shared ? kindId : null, date);
        _isShowing = true;
        (_shared.IsChecked, _private.IsChecked) = (tag == Tags.Shared, tag == Tags.Private);
        _isShowing = false;
        var kind = Sharing.Find(kindId);
        _label.Shared = kind is null || kind == Sharing.Usual ? Tags.Shared : kind.Name;
        AutomationProperties.SetName(_shared, _label.Shared);
        ToolTipService.SetToolTip(_shared, kind is null || date is not { } day ? "Shared: you pay for it together" : $"{SharingText.Label(kind)}: {SharingText.Pair(kind.On(day).Mine)}");
        _arrow.Visibility = Ui.Show(hasKinds);
    }
}
