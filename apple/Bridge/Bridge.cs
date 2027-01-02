using System.Text.Json;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using FinanceTracker.Excel;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <summary>Answers for the Swift app. Every answer has "ok", and "error" when it is false.</summary>
public static class Bridge
{
    private static readonly Lock Gate = new();
    private static readonly Stack<UndoStep> Done = new();
    private static DataFile? _file;
    private static Workspace? _data;
    private static ImportPage? _import;
    private static string? _replaced;
    // Something is being edited, so what another device did to all the data waits.
    private static volatile bool _isHeld;

    private static Workspace Data => _data ?? throw new InvalidOperationException("Nothing is open.");
    private static ImportPage Import => _import ??= new(Data);

    public static string Handle(string request)
    {
        try
        {
            var asked = JsonNode.Parse(request)!.AsObject();
            var what = (string)asked["do"]!;
            // At once, as it is said while a sync may be on its way.
            if (what == "hold")
            {
                _isHeld = (bool)asked["yes"]!;
                return Said([]);
            }
            // The folder can take its time, and the app is used meanwhile.
            if (what == "syncNow")
                return Said(SyncNow((bool?)asked["yes"] != false));
            // Nor for the files that come and go meanwhile.
            if (what.StartsWith("mirror", StringComparison.Ordinal))
                return Said(OfMirror(what, asked));
            // Not while a sync is on its way in the folder that this is about.
            if (what is "placeData" or "moveData" or "unlockFolder" or "encryptData" or "stopEncrypting" or "changePassphrase" or "goOnReadable" or "resetData" or "restoreSnapshot")
            {
                lock (OneSync)
                lock (Gate)
                    return Said(Answer(what, asked));
            }
            lock (Gate)
                return Said(Answer(what, asked));
        }
        catch (StaleException)
        {
            return new JsonObject { ["ok"] = false, ["error"] = "Your data was replaced meanwhile.", ["isStale"] = true }.ToJsonString();
        }
        catch (Exception ex)
        {
            // The kind of error goes into a report of a problem. Its message can hold a merchant and doesn't.
            return new JsonObject { ["ok"] = false, ["error"] = ex is RefusedException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}", ["kind"] = ex is RefusedException ? null : ex.GetType().Name, ["at"] = ex.StackTrace }.ToJsonString();
        }
    }

    /// <summary>The question is about data that was replaced since, by a reset or a snapshot. What it would change isn't there, or is as it is to stay.</summary>
    private sealed class StaleException : Exception;

    private static string Said(JsonObject answer)
    {
        answer["ok"] = true;
        return answer.ToJsonString();
    }

    private static CloudMirror? _mirror;

    // The folder on the device that the app keeps in step with the cloud. Fetching and sending is Swift's part.
    private static JsonObject OfMirror(string what, JsonObject asked)
    {
        string Text(string name) => (string?)asked[name] ?? throw new ArgumentException($"{name} is missing");
        CloudFile File() => asked["cloud"].Deserialize(AppleJson.Default.CloudFile) ?? throw new ArgumentException("cloud is missing");
        if (what == "mirrorOpen")
        {
            SharedFiles.Mirror = _mirror = new(Text("folder"));
            return new() { ["value"] = _mirror.Folder };
        }
        if (what == "mirrorClose")
        {
            SharedFiles.Mirror = _mirror = null;
            return [];
        }
        var mirror = _mirror ?? throw new InvalidOperationException("No mirror is open.");
        switch (what)
        {
            case "mirrorListed":
                var fetch = mirror.Listed(Text("name"), asked["clouds"].Deserialize(AppleJson.Default.ListCloudFile)!);
                return new() { ["isOther"] = fetch is null, ["fetch"] = JsonSerializer.SerializeToNode([.. fetch ?? []], AppleJson.Default.ListCloudFile) };
            case "mirrorArrived":
                return new() { ["isTaken"] = mirror.Arrived(File(), Text("path")) };
            case "mirrorToSend":
                return new() { ["names"] = new JsonArray([.. mirror.ToSend().Select(n => (JsonNode)n)]) };
            case "mirrorSent":
                mirror.Sent(File());
                return [];
            case "mirrorToRemove":
                return new() { ["files"] = new JsonArray([.. mirror.ToRemove().Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["id"] = f.Id })]) };
            case "mirrorRemoved":
                mirror.Removed(Text("name"));
                return [];
            default:
                throw new ArgumentException($"Unknown question: {what}");
        }
    }

    private static readonly Lock OneSync = new();

    // Only taking in and handing over what goes there holds up the questions of the screens.
    /// <param name="mayReplace">False while a dialog is open. What another device did to all the data is taken in once it is closed.</param>
    private static JsonObject SyncNow(bool mayReplace)
    {
        lock (OneSync)
        {
            var received = 0;
            while (true)
            {
                SyncJob? job;
                Workspace data;
                lock (Gate)
                    job = (data = Data).Sync.Prepare();
                if (job is null)
                    break;
                job.Run();
                lock (Gate)
                {
                    // Locked or closed meanwhile. It is taken in at the next start.
                    if (_data != data || (job.Replaces && (!mayReplace || _isHeld)))
                        break;
                    var result = data.FinishSync(job);
                    received += result.Received.Count;
                    data.SetLocal(SetupPage.WaitingFor, result.Waiting);
                    if (!result.IsMore)
                        break;
                }
            }
            return new() { ["received"] = received };
        }
    }

    private static JsonObject Answer(string what, JsonObject asked)
    {
        string Text(string name) => (string?)asked[name] ?? throw new ArgumentException($"{name} is missing");
        IReadOnlyCollection<string> Ids() => asked["ids"] is JsonArray ids ? ids.Select(i => (string)i!).ToHashSet() : [Text("id")];
        if (what is not ("open" or "close" or "setup") && _data is { } now && (int?)asked["generation"] is { } known && known != now.Generation)
            throw new StaleException();
        switch (what)
        {
            case "open":
                Close();
                Directory.CreateDirectory(Text("folder"));
                var (protect, unprotect) = SetupPage.KeptWith((string?)asked["deviceKey"]);
                _file = new DataFile(Text("folder")) { Protect = protect, Unprotect = unprotect };
                if (!_file.IsOpen)
                {
                    if (SetupPage.Key(_file.Note!, (string?)asked["passphrase"], (string?)asked["secret"]) is not { } key)
                        return new() { ["isLocked"] = true, ["way"] = SetupPage.WayName(_file.Way) };
                    _file.Unlock(key);
                }
                _data = new Workspace(_file.Open());
                (_data.Sync.Protect, _data.Sync.Unprotect) = (protect, unprotect);
                _data.EmptyRemovedFiles();
                _data.DeleteOldSnapshots();
                _data.Replaced += OnReplaced;
                return new() { ["isLocked"] = false, ["isEncrypted"] = _file.IsEncrypted, ["rows"] = Data.Rows.Count };
            case "close":
                Close();
                return [];
            case "import":
                var files = new JsonArray();
                foreach (var path in asked["files"]!.AsArray().Select(f => (string)f!))
                {
                    var file = new StatementImporter(Data).Import(path);
                    files.Add((JsonNode)new JsonObject
                    {
                        ["name"] = file.Name, ["status"] = file.Status.ToString(), ["bank"] = file.Bank, ["rows"] = file.Rows.Count, ["new"] = file.NewRowIds.Count, ["known"] = file.DuplicateRows,
                    });
                }
                return new() { ["files"] = files, ["months"] = new JsonArray([.. Data.Months.Select(m => (JsonNode)$"{m.Year}-{m.Month:00}")]) };
            case "rows":
                return new() { ["rows"] = new JsonArray([.. Data.Rows.Where(r => asked["month"] is null || YearMonth.Of(r.Tx.Date) == Month(Text("month"))).OrderByDescending(r => r.Tx.Date).ThenBy(r => r.Id, StringComparer.Ordinal).Select(Row)]) };
            case "summary":
                var summary = MonthSummary.For(Data, Month(Text("month")), mine: (bool?)asked["mine"] == true);
                return new()
                {
                    ["income"] = Amount(summary.Income), ["spending"] = Amount(summary.Spending), ["invested"] = Amount(summary.Invested), ["net"] = Amount(summary.Net), ["uncategorized"] = summary.Uncategorized.Count,
                    ["categories"] = Lines(summary.SpendingByCategory),
                };
            case "file":
                Done.Push(Data.SetCategory([Text("id")], Data.Tree.LeavesUnder(CategoryTree.Spending).Single(l => Data.Tree.Path(l.Id) == Text("category")).Id));
                return [];
            case "categories":
                return new() { ["categories"] = new JsonArray([.. Data.Tree.LeavesUnder(CategoryTree.Spending).Select(l => (JsonNode)Data.Tree.Path(l.Id))]) };
            case "undo":
                Data.Undo(Done.Pop());
                return [];
            case "share":
                Data.StartSharing(Text("partner"), Ratio.TryParse(Text("mine"), out var mine) ? mine : throw new ArgumentException("mine"), new OweStart(DateOnly.ParseExact(Text("from"), "yyyy-MM-dd", CultureInfo.InvariantCulture), 0));
                return [];
            case "owed":
                return new() { ["total"] = Amount(Owed.For(Data)?.Total ?? 0) };
            case "encrypt":
                _file!.Encrypt(DataFile.Create(Text("passphrase")), Unlocking.Passphrase);
                return [];
            case "connect":
                Data.Sync.Connect(Text("folder"));
                return [];
            case "folderIsAt":
                Data.Sync.IsNowAt(Text("folder"));
                return [];
            case "encryptSync":
                var (seal, syncKey) = SyncEncryption.Create(Text("passphrase"), Data.Sync.NextNumber());
                Data.Sync.Encrypt(seal, syncKey);
                return [];
            case "unlockSync":
                var locked = Data.Sync.Locked!;
                Data.Sync.Unlock(locked, SyncEncryption.Open(locked, Text("passphrase")) ?? throw new InvalidOperationException("That isn't the passphrase."));
                return [];
            case "sync":
                var job = Data.Sync.Prepare()!;
                job.Run();
                var result = Data.FinishSync(job);
                return new() { ["waiting"] = result.Waiting, ["isLocked"] = Data.Sync.Locked is not null };
            case "export":
                return Export(Text("path"), Month(Text("month")));
            case "sample":
                if (Data.Months.Count == 0)
                    SampleData.Fill(Data, Text("folder"));
                return [];
            case "state":
                return JsonSerializer.SerializeToNode(TransactionsPage.State(Data, Text("month")) is var state && Import.LastChange is { } imported ? state with { Undo = imported } : state, AppleJson.Default.AppState)!.AsObject();
            case "transactions":
                return JsonSerializer.SerializeToNode(TransactionsPage.Answer(Data, asked["query"].Deserialize(AppleJson.Default.TransactionsQuery)!), AppleJson.Default.TransactionsAnswer)!.AsObject();
            case "categoriesFor":
                return JsonSerializer.SerializeToNode(TransactionsPage.Categories(Data, (string?)asked["id"]), AppleJson.Default.CategoriesAnswer)!.AsObject();
            case "setCategory":
                PaymentPage.SetCategory(Data, Ids(), Text("category"));
                return [];
            case "setTag":
                PaymentPage.SetTag(Data, Ids(), Text("tag"));
                return [];
            case "sayTransfer":
                TransactionsPage.SayTransfer(Data, Text("id"), (bool)asked["yes"]!);
                return [];
            case "sayPayingBack":
                TransactionsPage.SayPayingBack(Data, Text("id"), (bool)asked["yes"]!, (bool?)asked["always"] == true);
                return [];
            case "leaveOut":
                TransactionsPage.LeaveOut(Data, Text("id"));
                return [];
            case "confirm":
                TransactionsPage.Confirm(Data, Ids());
                return [];
            case "details":
                return JsonSerializer.SerializeToNode(PaymentPage.Details(Data, Text("id")), AppleJson.Default.PaymentDetails)!.AsObject();
            case "setEvent":
                PaymentPage.SetEvent(Data, Ids(), (string?)asked["event"], (string?)asked["name"]);
                return [];
            case "split":
                PaymentPage.Split(Data, Text("id"), asked["lines"].Deserialize(AppleJson.Default.ListSplitWish)!);
                return [];
            case "join":
                PaymentPage.Join(Data, Text("id"));
                return [];
            case "setNote":
                PaymentPage.SetNote(Data, Text("id"), (string?)asked["note"]);
                return [];
            case "addFile":
                PaymentPage.AddFile(Data, Text("id"), Text("path"), DateOnly.FromDateTime(DateTime.Today));
                return [];
            case "removeFile":
                PaymentPage.RemoveFile(Data, Text("id"), Text("file"));
                return [];
            case "openFile":
                return new() { ["path"] = PaymentPage.OpenFile(Data, Text("id"), Text("file"), Text("folder")) };
            case "usualTag":
                return new() { ["tag"] = PaymentPage.UsualTag(Data, asked["payment"].Deserialize(AppleJson.Default.TypedPayment)!) };
            case "saveByHand":
                return new() { ["id"] = PaymentPage.Save(Data, asked["payment"].Deserialize(AppleJson.Default.TypedPayment)!) };
            case "deleteByHand":
                PaymentPage.Delete(Data, Text("id"));
                return [];
            case "summaryPage":
                return JsonSerializer.SerializeToNode(SummaryPage.Answer(Data, Text("month")), AppleJson.Default.SummaryAnswer)!.AsObject();
            case "keepSummaryChoices":
                SummaryPage.Keep(Data, asked["choices"].Deserialize(AppleJson.Default.SummaryChoices)!);
                return [];
            case "summaryPayments":
                return JsonSerializer.SerializeToNode(SummaryPage.Payments(Data, Text("month"), Text("name"), (bool?)asked["yes"] == true), AppleJson.Default.SummaryPayments)!.AsObject();
            case "exportReport":
                return new() { ["path"] = SummaryPage.Export(Data, asked["export"].Deserialize(AppleJson.Default.ExportWish)!, Text("folder")) };
            case "setup":
                return Setup();
            case "saveNames":
                SetupPage.SaveNames(Data, [.. asked["names"]!.AsArray().Select(n => (string)n!)]);
                return Setup();
            case "saveSharing":
                SetupPage.SaveSharing(Data, asked["sharing"].Deserialize(AppleJson.Default.SharingWish)!);
                return Setup();
            case "saveGoal":
                SetupPage.SaveGoal(Data, (int?)asked["percent"]);
                return Setup();
            case "finishSetup":
                SetupPage.Finish(Data);
                return Setup();
            case "placeData":
                SetupPage.Place(_file!, Data, asked["place"].Deserialize(AppleJson.Default.DataWish)!);
                return Setup();
            case "lookAt":
                return SyncFolder.Look(Text("folder"), Data.Sync.OwnName) is { } look ? new() { ["hasData"] = look.HasData, ["isEncrypted"] = look.IsEncrypted } : throw new RefusedException("Offworld Budget can’t read this folder. Choose another one.");
            case "unlockFolder":
                SetupPage.UnlockFolder(_file!, Data, Text("passphrase"));
                return Setup();
            case "setWay":
                SetupPage.SetWay(_file!, Text("passphrase"), (string?)asked["secret"]);
                return Setup();
            case "moveData":
                SetupPage.Move(_file!, Data, (string?)asked["folder"], (string?)asked["passphrase"]);
                return Setup();
            case "encryptData":
                SetupPage.TurnOn(_file!, Data, Text("passphrase"), (string?)asked["secret"]);
                return Setup();
            case "stopEncrypting":
                SetupPage.TurnOff(_file!, Data, Text("passphrase"));
                return Setup();
            case "changePassphrase":
                SetupPage.ChangePassphrase(_file!, Data, Text("passphrase"), Text("next"));
                return Setup();
            case "goOnReadable":
                SetupPage.GoOnReadable(_file!, Data);
                return Setup();
            case "snapshots":
                return JsonSerializer.SerializeToNode(SetupPage.Snapshots(Data), AppleJson.Default.SnapshotsAnswer)!.AsObject();
            case "takeSnapshot":
                Data.TakeSnapshot();
                return [];
            case "deleteSnapshot":
                Data.DeleteSnapshot(Text("id"));
                return [];
            case "restoreSnapshot":
                SetupPage.Restore(Data, Text("id"), (string?)asked["path"]);
                return Setup();
            case "resetData":
                Data.Reset(withSnapshots: (bool?)asked["yes"] == true);
                return Setup();
            case "settings":
                return JsonSerializer.SerializeToNode(SettingsPage.Answer(Data), AppleJson.Default.SettingsAnswer)!.AsObject();
            case "setRole":
                SettingsPage.SetRole(Data, Text("id"), Text("name"));
                return [];
            case "setInvesting":
                SettingsPage.SetInvesting(Data, Text("id"), (string?)asked["category"]);
                return [];
            case "changeNames":
                SettingsPage.ChangeNames(Data, [.. asked["ids"]!.AsArray().Select(n => (string)n!)], [.. asked["names"]!.AsArray().Select(n => (string)n!)]);
                return [];
            case "deleteFormat":
                SettingsPage.DeleteFormat(Data, Text("id"));
                return [];
            case "useRates":
                return JsonSerializer.SerializeToNode(SettingsPage.UseRates(Data, Text("path")), AppleJson.Default.RatesUsed)!.AsObject();
            case "splitLikeBefore":
                Data.SplitsLikeBefore = (bool)asked["yes"]!;
                return [];
            case "setShares":
                SettingsPage.SetShares(Data, (bool)asked["yes"]!);
                return [];
            case "startSharing":
                SettingsPage.StartSharing(Data, Text("name"), Text("note"));
                return [];
            case "setPartner":
                SettingsPage.SetPartner(Data, Text("name"));
                return [];
            case "setPayee":
                SettingsPage.SetPayee(Data, Text("name"));
                return [];
            case "setPayeeSure":
                SettingsPage.SetPayeeSure(Data, (bool)asked["yes"]!);
                return [];
            case "tryShare":
                return JsonSerializer.SerializeToNode(SettingsPage.Try(Data, asked["share"].Deserialize(AppleJson.Default.ShareWish)!), AppleJson.Default.ShareTry)!.AsObject();
            case "saveShare":
                SettingsPage.Save(Data, asked["share"].Deserialize(AppleJson.Default.ShareWish)!);
                return [];
            case "addKind":
                SettingsPage.AddKind(Data, Text("name"), Text("note"), (string?)asked["other"]);
                return [];
            case "renameKind":
                SettingsPage.RenameKind(Data, Text("id"), Text("name"));
                return [];
            case "makeUsual":
                SettingsPage.MakeUsual(Data, Text("id"));
                return [];
            case "deleteKind":
                SettingsPage.DeleteKind(Data, Text("id"), Text("other"));
                return [];
            case "setGoal":
                SettingsPage.SetGoal(Data, (int?)asked["percent"], (string?)asked["owed"]);
                return [];
            case "setOutside":
                SettingsPage.SetOutside(Data, Text("owed"), (string?)asked["month"]);
                return [];
            case "setFact":
                SettingsPage.SetFact(Data, Text("name"), (bool)asked["yes"]!);
                return [];
            case "nextToSuggest":
                var step = SuggestPage.Step(Data, (bool?)asked["yes"] == true);
                return new() { ["next"] = JsonSerializer.SerializeToNode(step.Next, AppleJson.Default.SuggestQuestion), ["hasNews"] = step.HasNews, ["generation"] = Data.Generation };
            case "suggested":
                SuggestPage.Answered(Data, [.. asked["ids"]!.AsArray().Select(i => (string)i!)], [.. asked["names"]!.AsArray().Select(n => (string)n!)], (string?)asked["note"]);
                return [];
            case "toMeasure":
                return JsonSerializer.SerializeToNode(SuggestPage.ToMeasure(Data), AppleJson.Default.MeasureAnswer)!.AsObject();
            case "measured":
                return JsonSerializer.SerializeToNode(SuggestPage.Measured(Data, Text("id"), (string?)asked["note"]), AppleJson.Default.Measured)!.AsObject();
            case "keepLocal":
                Data.SetLocal(Text("name"), (string?)asked["note"]);
                return [];
            case "local":
                return new() { ["value"] = Data.GetLocal(Text("name")) };
            case "partnerPage":
                return JsonSerializer.SerializeToNode(PartnerPage.Answer(Data, Text("month")), AppleJson.Default.PartnerAnswer)!.AsObject();
            case "partnerPayments":
                return JsonSerializer.SerializeToNode(PartnerPage.Payments(Data, Text("month"), Text("name")), AppleJson.Default.SummaryPayments)!.AsObject();
            case "tryPartnerPayment":
                return JsonSerializer.SerializeToNode(PartnerPage.Try(Data, asked["paid"].Deserialize(AppleJson.Default.PartnerWish)!), AppleJson.Default.PartnerTry)!.AsObject();
            case "savePartnerPayment":
                return new() { ["id"] = PartnerPage.Save(Data, asked["paid"].Deserialize(AppleJson.Default.PartnerWish)!) };
            case "deletePartnerPayment":
                PartnerPage.Delete(Data, Text("id"));
                return [];
            case "owedOn":
                return new() { ["owed"] = PartnerPage.OwedOn(Data, Text("date")) };
            case "settleUp":
                PartnerPage.Settle(Data, Text("date"), Text("owed"), (bool)asked["yes"]!);
                return [];
            case "removeSettled":
                PartnerPage.RemoveSettled(Data, Text("id"));
                return [];
            case "tryStart":
                return new() { ["owed"] = PartnerPage.TryStart(Data, Text("date"), Text("owed")) };
            case "saveStart":
                PartnerPage.SaveStart(Data, Text("date"), Text("owed"));
                return [];
            case "stopCounting":
                PartnerPage.Stop(Data);
                return [];
            case "whereIs":
                return JsonSerializer.SerializeToNode(TransactionsPage.WhereIs(Data, Text("id")), AppleJson.Default.ShownAt)!.AsObject();
            case "search":
                return JsonSerializer.SerializeToNode(SearchPage.Answer(Data, Text("name"), (bool?)asked["yes"] == true), AppleJson.Default.SearchAnswer)!.AsObject();
            case "paymentsBehind":
                return JsonSerializer.SerializeToNode(SearchPage.Behind(Data, Text("name"), (bool?)asked["yes"] == true), AppleJson.Default.SearchAnswer)!.AsObject();
            case "recentSearches":
                return new() { ["recent"] = new JsonArray([.. SearchPage.Recent(Data).Select(r => (JsonNode)r!)]) };
            case "keepSearch":
                SearchPage.Keep(Data, Text("name"));
                return [];
            case "forgetSearches":
                SearchPage.Forget(Data);
                return [];
            case "rules":
                return JsonSerializer.SerializeToNode(RulesPage.Answer(Data), AppleJson.Default.RulesAnswer)!.AsObject();
            case "openRule":
                return JsonSerializer.SerializeToNode(RulesPage.Open(Data, Text("id")), AppleJson.Default.RuleSheet)!.AsObject();
            case "ruleFromPayment":
                return JsonSerializer.SerializeToNode(RulesPage.FromRow(Data, Text("id")), AppleJson.Default.RuleSheet)!.AsObject();
            case "tryRule":
                return JsonSerializer.SerializeToNode(RulesPage.Try(Data, asked["rule"].Deserialize(AppleJson.Default.RuleWish)!), AppleJson.Default.RuleTry)!.AsObject();
            case "saveRule":
                return new() { ["id"] = RulesPage.Save(Data, asked["rule"].Deserialize(AppleJson.Default.RuleWish)!) };
            case "deleteRule":
                RulesPage.Delete(Data, Text("id"));
                return [];
            case "orderRules":
                RulesPage.Reorder(Data, [.. asked["ids"]!.AsArray().Select(i => (string)i!)]);
                return [];
            case "exportRules":
                return new() { ["paths"] = new JsonArray([.. RulesPage.Export(Data, Text("folder")).Select(p => (JsonNode)p!)]) };
            case "importRules":
                return JsonSerializer.SerializeToNode(RulesPage.Import(Data, [.. asked["paths"]!.AsArray().Select(p => (string)p!)]), AppleJson.Default.RulesImported)!.AsObject();
            case "tree":
                return JsonSerializer.SerializeToNode(CategoriesPage.Answer(Data), AppleJson.Default.TreeAnswer)!.AsObject();
            case "treeChoices":
                return JsonSerializer.SerializeToNode(CategoriesPage.Choices(Data, Text("id")), AppleJson.Default.TreeChoices)!.AsObject();
            case "categoryNameProblem":
                return new() { ["problem"] = CategoriesPage.NameProblem(Data, Text("name"), Text("category"), (string?)asked["id"]) };
            case "addCategory":
                return new() { ["id"] = CategoriesPage.Add(Data, asked["node"].Deserialize(AppleJson.Default.TreeWish)!) };
            case "renameCategory":
                CategoriesPage.Rename(Data, Text("id"), Text("name"));
                return [];
            case "setCategoryIcon":
                CategoriesPage.SetIcon(Data, Text("id"), (string?)asked["name"]);
                return [];
            case "setUsualTag":
                CategoriesPage.SetUsual(Data, Text("id"), Text("tag"));
                return [];
            case "mergeCategory":
                CategoriesPage.Merge(Data, Text("id"), Text("category"));
                return [];
            case "deleteCategory":
                CategoriesPage.Delete(Data, Text("id"), (string?)asked["category"], (bool?)asked["yes"] == true);
                return [];
            case "events":
                return JsonSerializer.SerializeToNode(EventsPage.Answer(Data), AppleJson.Default.EventsAnswer)!.AsObject();
            case "event":
                return JsonSerializer.SerializeToNode(EventsPage.Details(Data, Text("id")), AppleJson.Default.EventDetail)!.AsObject();
            case "findForEvent":
                return JsonSerializer.SerializeToNode(EventsPage.Find(Data, asked["search"].Deserialize(AppleJson.Default.EventSearch)!, (string?)asked["name"]), AppleJson.Default.EventFound)!.AsObject();
            case "saveEvent":
                return new() { ["id"] = EventsPage.Save(Data, (string?)asked["event"], (string?)asked["name"], Ids()) };
            case "renameEvent":
                EventsPage.Rename(Data, Text("id"), Text("name"));
                return [];
            case "mergeEvent":
                EventsPage.Merge(Data, Text("id"), Text("event"));
                return [];
            case "deleteEvent":
                EventsPage.Delete(Data, Text("id"));
                return [];
            case "takeOut":
                EventsPage.TakeOut(Data, Text("event"), Ids());
                return [];
            case "exportEvent":
                return new() { ["path"] = EventsPage.Export(Data, Text("id"), (bool?)asked["mine"] == true, Text("folder")) };
            case "regular":
                return JsonSerializer.SerializeToNode(RegularPage.Answer(Data), AppleJson.Default.RegularAnswer)!.AsObject();
            case "regularDetails":
                return JsonSerializer.SerializeToNode(RegularPage.Details(Data, Text("id")), AppleJson.Default.RegularDetail)!.AsObject();
            case "regularGuess":
                return JsonSerializer.SerializeToNode(RegularPage.Guess(Data, Text("id")), AppleJson.Default.RegularGuess)!.AsObject();
            case "regularChoices":
                return JsonSerializer.SerializeToNode(RegularPage.Choices(Data, Text("name")), AppleJson.Default.RegularChoices)!.AsObject();
            case "regularNames":
                return JsonSerializer.SerializeToNode(RegularPage.Names(Data, Text("id"), Text("name")), AppleJson.Default.RegularNames)!.AsObject();
            case "markRegular":
                RegularPage.Mark(Data, Text("id"), Text("every"), (bool?)asked["varies"]);
                return [];
            case "sayRegular":
                RegularPage.Say(Data, Text("id"), Text("name"));
                return [];
            case "joinRegular":
                RegularPage.Join(Data, Text("id"), Ids());
                return [];
            case "answerJoin":
                RegularPage.AnswerHint(Data, Text("id"), Text("other"), (bool)asked["yes"]!);
                return [];
            case "history":
                return JsonSerializer.SerializeToNode(HistoryPage.Part(Data, (string?)asked["range"], (string?)asked["name"]), AppleJson.Default.HistoryAnswer)!.AsObject();
            case "imports":
                return Imports();
            case "banks":
                return JsonSerializer.SerializeToNode(Import.Banks(), AppleJson.Default.BanksAnswer)!.AsObject();
            case "addStatements":
                Import.Add([.. asked["paths"]!.AsArray().Select(p => (string)p!)]);
                return Imports();
            case "importAnyway":
                Import.ImportAnyway(Text("id"));
                return Imports();
            case "removeStatement":
                Import.Remove(Text("id"));
                return Imports();
            case "setAccount":
                Import.SetAccount(Text("id"), Text("name"));
                return Imports();
            case "finishImport":
                Import.Finish();
                return Imports();
            case "statementRows":
                return JsonSerializer.SerializeToNode(Import.Rows(Text("id")), AppleJson.Default.FileRows)!.AsObject();
            case "guessFormat":
                return JsonSerializer.SerializeToNode(Import.Guess(Text("id")), AppleJson.Default.FormatGuess)!.AsObject();
            case "tryFormat":
                return JsonSerializer.SerializeToNode(Import.Try(Text("id"), asked["format"].Deserialize(AppleJson.Default.FormatWish)!), AppleJson.Default.FormatTry)!.AsObject();
            case "saveFormat":
                Import.Save(Text("id"), asked["format"].Deserialize(AppleJson.Default.FormatWish)!);
                return Imports();
            case "takeBack":
                if (Import.LastChange is not null)
                    Import.TakeBack();
                else if (Data.LastChange is { } last)
                    Data.TakeBack(last);
                return [];
            case "speed":
                return Speed((int)asked["rows"]!, Text("folder"));
            case "device":
                return new() { ["runtime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, ["rid"] = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, ["isCompiledAhead"] = !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported };
            default:
                throw new ArgumentException($"Nobody knows '{what}'.");
        }
    }

    private static JsonObject Setup() => JsonSerializer.SerializeToNode(SetupPage.Answer(_file!, Data) with { Generation = Data.Generation, Replaced = _replaced }, AppleJson.Default.SetupAnswer)!.AsObject();

    private static JsonObject Imports() => JsonSerializer.SerializeToNode(Import.Answer(), AppleJson.Default.ImportAnswer)!.AsObject();

    // What was imported or done before can't be taken back any more.
    private static void OnReplaced(DataReplaced how)
    {
        (_import, _replaced) = (null, how switch { DataReplaced.ResetElsewhere => "reset", DataReplaced.RestoredElsewhere => "restored", _ => "here" });
        Done.Clear();
        if (Data.Rows.Count == 0)
            SearchPage.Forget(Data);
    }

    private static void Close()
    {
        _data?.Dispose();
        (_data, _file, _import, _replaced) = (null, null, null, null);
        Done.Clear();
    }

    private static YearMonth Month(string text) => new(int.Parse(text[..4], CultureInfo.InvariantCulture), int.Parse(text[5..], CultureInfo.InvariantCulture));

    private static string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static JsonNode Row(LedgerRow row) => new JsonObject
    {
        ["id"] = row.Id, ["date"] = row.Tx.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["description"] = row.Tx.Description, ["counterparty"] = row.Tx.Counterparty, ["account"] = row.Tx.Account,
        ["amount"] = Amount(row.Tx.Amount), ["currency"] = row.Tx.Currency, ["category"] = row.CategoryId is { } id ? Data.Tree.Path(id) : null, ["tag"] = row.Tag, ["source"] = row.Source.ToString(), ["needsReview"] = row.NeedsReview,
    };

    private static JsonArray Lines(SpendingLine all) => new([.. all.Children.Select(l => (JsonNode)new JsonObject { ["name"] = l.Name, ["shared"] = Amount(l.Shared), ["private"] = Amount(l.Private), ["total"] = Amount(l.Total) })]);

    // Written, and read again from the file.
    private static JsonObject Export(string path, YearMonth month)
    {
        MonthExport.Write(path, Data.RowsAs(false), Data.Tree, Period.Of(month), Data.Events, Data.Sharing, currency: Data.BaseCurrency);
        using var book = new XLWorkbook(path);
        return new() { ["sheets"] = new JsonArray([.. book.Worksheets.Select(s => (JsonNode)$"{s.Name}: {s.LastRowUsed()?.RowNumber()} rows")]) };
    }

    /// <summary>Invented payments of some years, in a database of their own.</summary>
    private static JsonObject Speed(int count, string folder)
    {
        Directory.CreateDirectory(folder);
        string[] shops = ["LIDL TALLINN", "CIRCLE K", "QUIBBLE", "FERN AND FEATHER", "SUNDAY OVEN", "PUZZLE ATTIC", "PARCEL SHOP", "NETFLIX.COM", "BOLT.EU", "ORCHARD"];
        var csv = new StringBuilder("\"Account\";\"Document No.\";\"Date\";\"Beneficiary's account\";\"Beneficiary's name\";\"Beneficiary's bank code\";\"Type\";\"(D/C)\";\"Amount\";\"Reference number\";\"Archive ID\";\"Description\";\"Fee\";\"Currency\";\"Personal code or register code\"\n");
        for (var i = 0; i < count; i++)
        {
            var date = new DateOnly(2020, 1, 1).AddDays((int)(i * 2100L / count));
            csv.Append(CultureInfo.InvariantCulture, $"\"EE000000000000000001\";\"{i}\";\"{date:dd.MM.yyyy}\";\"\";\"{shops[i * 7 % shops.Length]}\";\"\";\"MK\";\"D\";\"{3 + i * 37 % 90},{i * 13 % 100:00}\";\"\";\"{date:yyyyMMdd}{i:00000000}\";\"{shops[i * 7 % shops.Length]} card payment\";\"0,00\";\"EUR\";\"\"\n");
        }
        var path = Path.Combine(folder, "years.csv");
        File.WriteAllText(path, csv.ToString());
        foreach (var old in Directory.GetFiles(folder, "data*"))
            File.Delete(old);
        double Time(Action run)
        {
            var clock = Stopwatch.StartNew();
            run();
            return Math.Round(clock.Elapsed.TotalSeconds, 2);
        }
        Workspace? w = null;
        ImportedFile? file = null;
        try
        {
            var answer = new JsonObject();
            answer["importSeconds"] = Time(() => { w = new Workspace(new DataFile(folder).Open()); file = new StatementImporter(w).Import(path); });
            answer["rows"] = file!.NewRowIds.Count;
            answer["workOutSeconds"] = Time(() => _ = w!.Rows.Count);
            answer["summarySeconds"] = Time(() => MonthSummary.For(w!, w!.Months[0]));
            answer["changeSeconds"] = Time(() => { w!.SetCategory([w.Rows[0].Id], w.Tree.LeavesUnder(CategoryTree.Spending).First().Id); _ = w.Rows.Count; });
            w!.Dispose();
            answer["openAgainSeconds"] = Time(() => { w = new Workspace(new DataFile(folder).Open()); _ = w.Rows.Count; });
            return answer;
        }
        finally
        {
            w?.Dispose();
        }
    }
}
