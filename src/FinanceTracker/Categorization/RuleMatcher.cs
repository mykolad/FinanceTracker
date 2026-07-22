using System.Text.RegularExpressions;
using FinanceTracker.Models;

namespace FinanceTracker.Categorization;

/// <summary>
/// The matching engine shared by the category and tag passes. Both are ordered,
/// first-match-wins lists over the same conditions; only the outcome differs.
/// </summary>
public sealed class RuleMatcher
{
    private readonly Dictionary<string, Regex> _regexCache = [];

    public bool Matches(RuleBase rule, Transaction tx)
    {
        var text = tx.MatchText;

        if (rule.Any is { Count: > 0 } &&
            !rule.Any.Any(s => text.Contains(s, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (rule.All is { Count: > 0 } &&
            !rule.All.All(s => text.Contains(s, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (!string.IsNullOrEmpty(rule.Regex) && !GetRegex(rule.Regex).IsMatch(text))
            return false;

        if (!string.IsNullOrEmpty(rule.Bank) &&
            !tx.Bank.Equals(rule.Bank, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrEmpty(rule.Account) &&
            !tx.Account.Contains(rule.Account, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrEmpty(rule.Direction))
        {
            var wantsOut = rule.Direction.Equals("out", StringComparison.OrdinalIgnoreCase);
            if (wantsOut != tx.Amount < 0)
                return false;
        }

        var magnitude = Math.Abs(tx.Amount);
        if (rule.AmountMin is { } min && magnitude < min)
            return false;
        if (rule.AmountMax is { } max && magnitude > max)
            return false;

        if (!rule.MatchesExtra(tx))
            return false;

        // A rule with no conditions at all would match every transaction - almost
        // certainly a config mistake, so refuse it rather than swallow the file.
        return HasAnyCondition(rule);
    }

    private static bool HasAnyCondition(RuleBase rule) =>
        rule.Any is { Count: > 0 } || rule.All is { Count: > 0 }
        || !string.IsNullOrEmpty(rule.Regex) || !string.IsNullOrEmpty(rule.Bank)
        || !string.IsNullOrEmpty(rule.Account) || !string.IsNullOrEmpty(rule.Direction)
        || rule.AmountMin is not null || rule.AmountMax is not null
        || rule.HasExtraCondition;

    private Regex GetRegex(string pattern)
    {
        if (!_regexCache.TryGetValue(pattern, out var regex))
        {
            regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
            _regexCache[pattern] = regex;
        }
        return regex;
    }
}
