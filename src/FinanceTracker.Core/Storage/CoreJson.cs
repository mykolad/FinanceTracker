using System.Text.Json;
using System.Text.Json.Serialization;
using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Storage;

/// <summary>
/// Every type that Core reads or writes as JSON. The code for them is made at build time, as an iPad allows none to be made while the app
/// runs. One that is missing here is an error the first time it is used, on every system.
///
/// A property that has a default, or that holds what this version doesn't know, needs <c>set</c> and not <c>init</c>: this code sets every
/// <c>init</c> property, so one that isn't in the text would lose its default without a word. CoreJsonTests looks for that.
/// </summary>
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool?))]
[JsonSerializable(typeof(double?))]
[JsonSerializable(typeof(decimal?))]
[JsonSerializable(typeof(JsonElement?))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(HashSet<string>))]
[JsonSerializable(typeof(IEnumerable<string>))]
[JsonSerializable(typeof(IReadOnlySet<string>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(IReadOnlyCollection<string>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, HashSet<string>>))]
[JsonSerializable(typeof(Dictionary<string, SyncFolder.KnownFolder>))]
[JsonSerializable(typeof(RulesConfig))]
[JsonSerializable(typeof(TagsConfig))]
[JsonSerializable(typeof(CategoriesConfig))]
[JsonSerializable(typeof(AppRule))]
[JsonSerializable(typeof(CsvFormat))]
[JsonSerializable(typeof(FiledAs))]
[JsonSerializable(typeof(List<SplitLine>))]
[JsonSerializable(typeof(Suggestion))]
[JsonSerializable(typeof(ImportRecord))]
[JsonSerializable(typeof(InvestingAccount))]
[JsonSerializable(typeof(Workspace.StoredTransaction))]
[JsonSerializable(typeof(Workspace.StoredByHand))]
[JsonSerializable(typeof(Workspace.StoredFile))]
[JsonSerializable(typeof(Workspace.StoredSearch))]
[JsonSerializable(typeof(Change))]
[JsonSerializable(typeof(SyncJob.EndMark))]
[JsonSerializable(typeof(SyncSeal))]
[JsonSerializable(typeof(CombinedFiles))]
[JsonSerializable(typeof(List<SyncFolder.Replaced>))]
[JsonSerializable(typeof(SharedSnapshot))]
[JsonSerializable(typeof(CloudMirror.Known))]
[JsonSerializable(typeof(SyncEncryption.Head))]
[JsonSerializable(typeof(DataNote))]
[JsonSerializable(typeof(HiddenSides))]
[JsonSerializable(typeof(ModelRequest))]
[JsonSerializable(typeof(ModelReply))]
internal sealed partial class CoreJson : JsonSerializerContext;
