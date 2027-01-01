using FinanceTracker.Ledger;
using FinanceTracker.Suggestions;

namespace FinanceTracker.App.Services;

/// <summary>
/// The Suggested step, while the user carries on: their own history first, then the model for what is left.
///
/// It goes merchant by merchant, the one with the most rows first, and looks again before each what is still
/// open. So whatever the user files in the meantime saves the model the work, and a merchant is asked about once.
/// Only the model's own work leaves the window's thread.
/// </summary>
internal sealed class BackgroundSorter
{
    // Each save works out the whole ledger again, so answers are saved a few at a time.
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(5);

    private readonly HashSet<string> _wanted = [];
    private readonly HashSet<string> _seen = [];
    private IReadOnlyList<string> _current = [];
    private readonly Dictionary<(ModelChoice Model, string Merchant, bool IsOut), Suggestion?> _answers = [];
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;

    public bool IsRunning => _stop is not null;

    /// <summary>Merchants dealt with, and merchants still to look at.</summary>
    public int Done { get; private set; }
    public int Left { get; private set; }

    /// <summary>How many merchants among these rows are still to be looked at, the one being looked at included.</summary>
    public int LeftOf(IReadOnlySet<string> rowIds) =>
        !IsRunning ? 0 : Open().Count(g => g.Any(r => rowIds.Contains(r.Id))) + (_current.Any(rowIds.Contains) ? 1 : 0);

    /// <summary>The same for every row it was given.</summary>
    public int LeftOfAll => !IsRunning ? 0 : Open().Count + (_current.Count > 0 ? 1 : 0);

    /// <summary>Why it stopped before the end, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>When it starts, after every merchant, and when it stops.</summary>
    public event EventHandler? Changed;

    /// <summary>Adds rows to look at, and starts if it isn't running.</summary>
    public void Start(IEnumerable<string> rowIds)
    {
        // What went wrong last time says nothing about these rows, also when there is nothing to do for them.
        if (!IsRunning)
            Problem = null;
        // Turned off or removed, perhaps while a run was ending.
        if (!AppServices.Model.IsOn)
        {
            _wanted.Clear();
            return;
        }
        _wanted.UnionWith(rowIds);
        if (IsRunning)
            return;
        _seen.Clear();
        _answers.Clear();
        if (Next() is null)
            return;
        Done = 0;
        _stop = new CancellationTokenSource();
        _run = RunAsync(_stop.Token);
        // After a download nobody else says so, and the first answer can take a minute.
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops after the merchant being looked at. What was found is kept, unless the data was replaced.</summary>
    public void Stop()
    {
        _wanted.Clear();
        _stop?.Cancel();
    }

    /// <summary>Stops, and waits until the model is out of memory.</summary>
    public async Task StopAsync()
    {
        // A run that ends can start another for rows that came in meanwhile.
        while (IsRunning)
        {
            Stop();
            await _run;
        }
    }

    // Under the ids they are shown with now, as a fuller statement can have come in since.
    private List<IGrouping<(string, bool), LedgerRow>> Open() =>
        Sorter.Open(_wanted).Where(r => !_seen.Contains(r.Id)).GroupBy(r => (Merchant.GroupKey(r.Tx), r.Tx.Amount < 0)).ToList();

    private IGrouping<(string, bool), LedgerRow>? Next()
    {
        var open = Open();
        Left = open.Count;
        return open.MaxBy(g => g.Count());
    }

    private async Task RunAsync(CancellationToken cancellation)
    {
        var found = new List<(string RowId, Suggestion Suggestion)>();
        var saved = DateTimeOffset.Now;
        var generation = AppServices.Workspace.Generation;
        var isLoaded = false;
        try
        {
            while (Next() is { } merchant)
            {
                cancellation.ThrowIfCancellationRequested();
                _current = merchant.Select(r => r.Id).ToList();
                _seen.UnionWith(_current);
                var workspace = AppServices.Workspace;
                var history = new HistorySuggester(workspace.Tree, workspace.Rows);
                var known = merchant.Select(r => (Row: r, Suggestion: history.Suggest(r.Tx))).ToList();
                // Rows imported in the meantime can be of a merchant that was asked about already.
                // By the same model, that is: after a switch the new one is asked.
                var asked = (AppServices.Model.Chosen, merchant.Key.Item1, merchant.Key.Item2);
                if (!_answers.TryGetValue(asked, out var answer) && known.Any(k => k.Suggestion is not { Confidence: Confidence.High }))
                {
                    // Before it: loading that stops half-way can have the model in memory already.
                    isLoaded = true;
                    var row = merchant.First().Tx;
                    answer = await AppServices.Model.SuggestAsync(row, workspace.Tree, history.Examples(row, 24), cancellation);
                    _answers[asked] = answer;
                }
                foreach (var (row, own) in known)
                {
                    // Where the user's own rows point two ways, the model doesn't get to settle it.
                    if ((own is { Confidence: Confidence.High } or { Alternatives.Count: > 0 } ? own : answer ?? own) is { } suggestion)
                        found.Add((row.Id, suggestion.MadeFor(row.Tx)));
                }
                Done++;
                _current = [];
                if (DateTimeOffset.Now - saved > SaveEvery)
                {
                    Save();
                    saved = DateTimeOffset.Now;
                }
                Changed?.Invoke(this, EventArgs.Empty);
            }
            _wanted.Clear();
        }
        catch (OperationCanceledException)
        {
            // Stop has cleared the rows, so what is wanted now was asked for since.
        }
        catch (Exception ex)
        {
            // The model not starting must never stand between the user and their rows.
            Problems.Log.Note(ex);
            Problem = ex.Message;
            // Not tried again by itself.
            _wanted.Clear();
        }
        finally
        {
            Save();
            try
            {
                if (isLoaded)
                    await AppServices.Model.UnloadAsync();
            }
            catch (Exception ex)
            {
                Problems.Log.Note(ex);
                Problem ??= ex.Message;
            }
            _stop = null;
            _current = [];
            Left = 0;
            // Rows that came in while this run was ending.
            if (_wanted.Count > 0)
                Start([]);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        void Save()
        {
            // All the data was replaced since. A snapshot has the same rows, and is to stay as it was taken.
            if (generation != AppServices.Workspace.Generation)
            {
                found.Clear();
                return;
            }
            // Not for rows the user has filed since, nor into a category that was deleted while the model was thinking.
            var tree = AppServices.Workspace.Tree;
            var open = Sorter.Open().Select(r => r.Id).ToHashSet();
            AppServices.Workspace.SetSuggestions(found.Where(f => open.Contains(f.RowId) && tree.Leaf(f.Suggestion.CategoryId) is not null).ToList());
            found.Clear();
        }
    }
}
