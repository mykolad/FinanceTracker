namespace FinanceTracker.Ledger;

public enum FlowKind { Income, Savings, Spending, Invested, Left, Returned, Category, Part }

/// <summary>A block of the flow.</summary>
/// <param name="Column">0 where it comes from, 1 what it went on, 2 the categories, 3 the parts of one of them.</param>
/// <param name="Share">Its share of what its column is measured by: money in, income, spending, or the category.</param>
/// <param name="Members">The categories gathered into this one, when it is "Other".</param>
public sealed record FlowNode(string Id, FlowKind Kind, int Column, string Name, decimal Value, decimal? Share, int Members = 0)
{
    public double Top { get; internal set; }
    public double Height { get; internal set; }
}

/// <summary>What goes from one block to another. The two ends can differ: categories add up to more than the spending when another got money back.</summary>
public sealed record FlowLink(FlowNode From, FlowNode To, decimal Value)
{
    public double FromTop { get; internal set; }
    public double FromHeight { get; internal set; }
    public double ToTop { get; internal set; }
    public double ToHeight { get; internal set; }
}

/// <summary>Where a month's money came from and went.</summary>
public sealed class MoneyFlow
{
    public const string Other = "other";
    private const decimal LeastShown = 0.05m;

    public required IReadOnlyList<FlowNode> Nodes { get; init; }
    public required IReadOnlyList<FlowLink> Links { get; init; }

    /// <summary>How much more went out than came in. It came from what was saved before.</summary>
    public required decimal FromSavings { get; init; }

    /// <summary>Categories that got more back than was spent. They can't be drawn, and lower the spending.</summary>
    public required IReadOnlyList<SpendingLine> Refunded { get; init; }

    /// <summary>The parts of the chosen category, also where there is no room to draw them.</summary>
    public required IReadOnlyList<FlowNode> Parts { get; init; }

    public bool IsEmpty => Nodes.Count == 0;

    /// <param name="chosen">The category whose parts are shown: an id, or <see cref="Other"/>.</param>
    /// <param name="drawParts">Whether there is a column for the parts.</param>
    public static MoneyFlow For(MonthSummary month, CategoryTree tree, IEnumerable<LedgerPart> incomeParts, string? chosen = null, bool drawParts = true)
    {
        var (nodes, links) = (new List<FlowNode>(), new List<FlowLink>());
        var lines = month.SpendingByCategory.Children;
        var spent = month.SpendingByCategory.Total;
        var fromSavings = 0m;
        FlowNode? spending = null;
        if (month.Tag is null)
        {
            (spent, var invested, var left) = (Math.Max(0, -month.Spending), Math.Max(0, month.Invested), Math.Max(0, month.Net));
            fromSavings = Math.Max(0, -month.Net);
            var sources = incomeParts.GroupBy(p => p.CategoryId!).Select(g => (Id: g.Key, tree.Find(g.Key)!.Name, Value: g.Sum(p => p.Amount))).Where(s => s.Value > 0).OrderByDescending(s => s.Value).ToList();
            // Income taken back, by an employer say, is rare. Then the sources are drawn as what was left of them together.
            if (sources.Sum(s => s.Value) != month.Income)
                sources = month.Income > 0 ? [("income", "Income", month.Income)] : [];
            if (month.Invested < 0)
                sources.Add(("investments", "From investments", -month.Invested));
            if (month.Spending > 0)
                sources.Add(("refunds", "Refunds", month.Spending));
            var whole = sources.Sum(s => s.Value) + fromSavings;
            if (whole == 0)
                return Empty();
            var from = sources.Select(s => new FlowNode(s.Id, FlowKind.Income, 0, s.Name, s.Value, s.Value / whole)).ToList();
            if (fromSavings > 0)
                from.Add(new FlowNode("savings", FlowKind.Savings, 0, "From savings", fromSavings, fromSavings / whole));
            decimal? OfIncome(decimal value) => month.Income > 0 ? value / month.Income : null;
            var to = new[]
            {
                new FlowNode("spending", FlowKind.Spending, 1, "Spending", spent, OfIncome(spent)), new FlowNode("invested", FlowKind.Invested, 1, "Invested", invested, OfIncome(invested)),
                new FlowNode("left", FlowKind.Left, 1, "Left over", left, OfIncome(left)), new FlowNode("returned", FlowKind.Returned, 1, "Income returned", Math.Max(0, -month.Income), null),
            }.Where(n => n.Value > 0).ToList();
            spending = to.FirstOrDefault(n => n.Kind == FlowKind.Spending);
            links.AddRange(from.SelectMany(f => to.Select(t => new FlowLink(f, t, f.Value * t.Value / whole))));
            nodes.AddRange([.. from, .. to]);
        }
        else if (spent > 0)
        {
            nodes.Add(spending = new FlowNode("spending", FlowKind.Spending, 1, $"{month.Tag} spending", spent, null));
        }

        var parts = new List<FlowNode>();
        if (spending is not null)
        {
            var shown = lines.Where(l => l.Total > 0).ToList();
            var small = shown.Where(l => l.Total < LeastShown * spent).ToList();
            // One small category can just as well have its own name.
            if (small.Count < 2)
                small = [];
            var categories = shown.Except(small).Select(l => new FlowNode(l.Id, FlowKind.Category, 2, l.Name, l.Total, l.Total / spent)).ToList();
            if (small.Count > 0)
                categories.Add(new FlowNode(Other, FlowKind.Category, 2, "Other", small.Sum(l => l.Total), small.Sum(l => l.Total) / spent, small.Count));
            nodes.AddRange(categories);
            links.AddRange(categories.Select(c => new FlowLink(spending, c, c.Value)));
            if (categories.FirstOrDefault(c => c.Id == chosen) is { } category)
            {
                var members = (chosen == Other ? small : lines.First(l => l.Id == chosen).Children).Where(l => l.Total > 0).OrderByDescending(l => l.Total);
                parts.AddRange(members.Select(l => new FlowNode(l.Id, FlowKind.Part, 3, l.Name, l.Total, l.Total / category.Value)));
                if (drawParts)
                {
                    nodes.AddRange(parts);
                    links.AddRange(parts.Select(p => new FlowLink(category, p, p.Value)));
                }
            }
        }
        return new MoneyFlow { Nodes = nodes, Links = links, FromSavings = fromSavings, Refunded = lines.Where(l => l.Total < 0).ToList(), Parts = parts };

        static MoneyFlow Empty() => new() { Nodes = [], Links = [], FromSavings = 0, Refunded = [], Parts = [] };
    }

    /// <summary>Puts the blocks under each other in their columns, all to one scale, and the links along their sides.</summary>
    public void Place(double height, double gap, double top = 10)
    {
        if (IsEmpty)
            return;
        var columns = Nodes.GroupBy(n => n.Column).ToList();
        // Every block is at least 2 high, so the smallest take more than their share. The others make room for that.
        double Scale(IGrouping<int, FlowNode> column)
        {
            var room = Math.Max(2.0 * column.Count(), height - 2 * top - gap * (column.Count() - 1));
            var (low, high) = (0.0, room / (double)column.Max(n => n.Value));
            for (var i = 0; i < 50; i++)
            {
                var middle = (low + high) / 2;
                (low, high) = column.Sum(n => Math.Max(2, (double)n.Value * middle)) > room ? (low, middle) : (middle, high);
            }
            return low;
        }
        var scale = columns.Min(Scale);
        foreach (var column in columns)
        {
            var y = top;
            foreach (var node in column)
            {
                (node.Top, node.Height) = (y, Math.Max(2, (double)node.Value * scale));
                y += node.Height + gap;
            }
        }
        // Along each side in the order of the blocks they go to, sharing out its height.
        foreach (var side in Links.GroupBy(l => l.From))
        {
            var (y, whole) = (side.Key.Top, side.Sum(l => l.Value));
            foreach (var link in side)
            {
                (link.FromTop, link.FromHeight) = (y, side.Key.Height * (double)(link.Value / whole));
                y += link.FromHeight;
            }
        }
        foreach (var side in Links.GroupBy(l => l.To))
        {
            var (y, whole) = (side.Key.Top, side.Sum(l => l.Value));
            foreach (var link in side)
            {
                (link.ToTop, link.ToHeight) = (y, side.Key.Height * (double)(link.Value / whole));
                y += link.ToHeight;
            }
        }
    }
}
