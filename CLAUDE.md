# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Offline replacement for the Spiir app. Parses SEB, Revolut, LHV and Wise CSV statement
exports and the standard XML of other banks, categorises and tags transactions from JSON config, writes an Excel
report the user edits by hand afterwards.

Runs fully offline. The only network access is the first NuGet restore. Keep it
that way — no bank APIs, no telemetry, no cloud services. The Windows app adds
three exceptions, all started by the user: the one-time AI model download, the
download of the European Central Bank's exchange rates and the Microsoft Store
purchase. The iPad and Mac app adds one, also started by the user: its own folder in
the user's OneDrive, which it asks Microsoft for itself.

Three front ends share `src/FinanceTracker.Core`: the console app
(`src/FinanceTracker`), which everything below describes unless it says
otherwise, the Windows app (`src/FinanceTracker.App`, see **Windows app**), and the
iPad and Mac app (`apple`, see **iPad and Mac app**).

## Commands

```powershell
dotnet build src\FinanceTracker                 # build
dotnet run --project src\FinanceTracker         # input\*.csv -> output\finance-<data-month>.xlsx
dotnet run --project src\FinanceTracker -- --dump-csv dump.csv   # flat CSV of parsed rows
dotnet test FinanceTracker.CrossPlatform.slnf   # tests; the filter leaves out the Windows app
dotnet run --project src\FinanceTracker.App     # the Windows app
tests\ClickTest\run.ps1                        # uses the Windows app at random, looking for crashes
```

Options: `--input <dir>`, `--output <file>`, `--config-dir <dir>`, `--rules <file>`,
`--categories <file>`, `--tags <file>`, `--dump-csv <file>`. Bank format is sniffed
from file contents (`IStatementParser.CanParse`), so filenames don't matter.

Config is resolved per file (`ResolveConfig` in `Program.cs`), first hit wins:
explicit `--rules`/etc. → `<config-dir>/<name>.json` (from `--config-dir` or the
`FINANCETRACKER_CONFIG` env var) → `config/<name>.json` (git-ignored personal
copy) → `config/<name>.example.json` (tracked template). The real config is
personal data and stays out of git; only the `*.example.json` templates are
tracked. A fresh clone therefore runs on the templates.

`tests/FinanceTracker.Tests` (xUnit) covers the parsers, rule ordering, tagging and
transfer pairing against made-up fixtures in `tests/FinanceTracker.Tests/Fixtures/`
and the tracked `config/*.example.json` templates. It does not cover the Excel
writer: workbook changes still need the Excel COM checks below.

## Architecture

The stages live in `src/FinanceTracker.Core`. Five stages, `Program.cs` wires them:

1. **Parse** (`Parsing/`) — each `IStatementParser` sniffs a file and yields
   normalised `Transaction`s. `Amount` is signed: negative = money out.
2. **Categorise** (`Categorization/`) — `Categorizer` applies `config/rules.json`,
   first match wins, falling back to `Uncategorized`.
3. **Tag** (`Categorization/Tagger.cs`) — applies `config/tags.json`, assigning the
   second axis (Shared vs Private), falling back to `Untagged`.
4. **Match transfers** (`Matching/TransferMatcher.cs`) — pairs the two legs of each
   internal transfer, labelling the rest `unmatched`.
5. **Write** (`Excel/ReportWriter.cs`) — ClosedXML workbook: Transactions,
   Transfers, Summary, Categories. The default output name follows the data's
   month (`finance-2026-06.xlsx`), not the run date, so re-running a month
   overwrites its file instead of accumulating near-duplicates.

`RuleMatcher` is the one matching engine both rule passes share; `RuleBase` holds
the common conditions and `MatchesExtra`/`HasExtraCondition` are the hooks a
subclass extends (`TagRule` uses them for `whenCategory`/`whenSubcategory`).

The three config files are user-owned and are the intended way to change
behaviour — prefer editing config over adding code.

**The tree is section > category > subcategory** (`config/categories.json`,
nested). The four sections — `Income`, `Spending`, `Investments`, `Transfers` —
are fixed in meaning: `Net` excludes `Transfers`, and the family budget counts
only `Spending`. Nested rather than a flat list plus a section map, so a category
belongs to exactly one section by construction and cannot be orphaned or
double-counted.

**The report has exactly one editable classification cell per row**: `Category
path`, a dropdown holding `Section > Category > Subcategory` (built by
`ReportWriter.BuildPath`). `Section`, `Category` and `Subcategory` are all
`INDEX`/`MATCH` formulas over the flat leaf table on the Categories sheet, so one
choice settles all three and they cannot contradict each other. Keep it that way:
making any of the three editable again reintroduces the need to update levels by
hand and lets a row claim a category its subcategory does not belong to.

`SUMIFS` in the Summary keys off the derived columns, not a list of category
names, so section totals survive tree changes. A category missing from the tree
resolves to blank and is counted by the `Rows outside a section` check; the writer
emits `? > Category > Subcategory` for it so the row stays visible rather than
being filed somewhere plausible.

**Tags are a second, orthogonal axis, not a sub-level of the category tree.**
Category = what the money went on, tag = whose it is. They deliberately live in
separate rule lists: folding `tag` into a category rule would chain the two
dimensions to one first-match decision, so a merchant could not be re-tagged
without disturbing its category.

## Windows app

People know it as **Offworld Budget** (`AppServices.Name`); the repository, projects, namespaces
and environment variables keep the name FinanceTracker, as does the console app. Its data is in
`%LOCALAPPDATA%\Offworld Budget`, what PCs share in `OneDrive\Apps\Offworld Budget` unless the
user chose another folder, and exports in `Documents\Offworld Budget`.

WinUI 3 for Windows 11 only, unpackaged for development; `-p:FinanceTrackerPackage=true` builds the
Store package (`docs/STORE.md`). What the Store page says is in `docs/store-listing.md`, and the help pages in `site/` quote the app's buttons and messages: change both along with what they describe. CI builds it on Windows in its own job, and the
Linux job uses `FinanceTracker.CrossPlatform.slnf`.

**Nothing the rules decide is stored.** `Workspace` holds the bank rows, the
rules, the tree and what the user said about a row (`Assignment`);
`LedgerBuilder` works every row out from those. That is what guarantees that the
user's choice beats a rule and a rule beats a suggestion, and it lets the rule
editor preview a change by building the ledger with the edited rules. Don't
start storing a rule's result.

**The same goes for what the app learns.** `Habits` works out from the user's past
choices how a merchant is usually filed, without a question or a message: one choice files the payments after it (`RowSource.Learned`). Where the
merchant goes different ways, the amount tells fuel from coffee where it can, and otherwise the most frequent way is suggested and waits for See summary.
Only choices made about *earlier* rows may file a row without
asking, or a correction today would quietly refile last spring. A rule saved after
the choices outranks them. Transfers and investments are only offered. Money back from a shop goes where its payments go.

**The tag always comes from the category or a tag rule, and is never learned.** Another tag on a row, or on a group, is about those rows only.
A lasting exception is a category of its own with that tag. So a row that is accepted keeps its category, and a tag only when the user gave it one.
Choosing a category stores no tag, so one that was given on another PC a little earlier stays (`TagAndCategoryOnTwoPcsTests`).
Nor does a tag replace a category: the learned one that it writes down (`SetTag`) is older than any edit, so one chosen on another PC wins.

**What was accepted never changes by itself** (`Workspace.CommitDecision`). `AcceptReview` writes down what was learned. A row filed without
ever waiting for review is noted as it was (`Assignment.Filed`) when a change of any kind, such as a decision, paying back, cash or an import, would file it
differently. The change is tried out first (`StateStore.Try`), so that all of it is stored, and taken back, at once. That note is no choice: it teaches nothing, and whatever the user says of the row, here or on another PC, and any newer
rule beats it. What a rule filed and the user accepted goes by the rules alone from then on, whatever is chosen for the merchant. Once no rule covers it, the user is asked. Rows that do change with a decision are in review until See summary, and follow when the user changes their mind. A row that got a tag and
nothing else teaches nothing either (`LedgerRow.IsKept`). What arrives from another PC is worked out the same on both, with no note, as one PC could
otherwise take back what is just being reviewed on the other.

**What is learned of a person goes by the name and the description** (`Habits.GoesByText`, `Merchant.IsPerson`), and so for the user's own name: that is on
savings, pocket money and plain transfers alike. A person is told by a bank transfer to two to four words without a company's, such as OÜ. No rule is made for
them, and a description that a bank writes for any payment only gives a suggestion. Filing one payment to the user's own name leaves those with another description transfers.

**Review is called "Transactions" on screen**, and its two tabs "Money in and out" and "Transfers", so that no tab has the page's name. The code and this file
say Review. The cards on Summary open it with what each figure is made of (`MonthSummary.Behind`), and with a line on why the rows can add up to something else.

**Review can be grouped by merchant, category, tag or account** (`RowGroups`). A row is in one group, as it is filed now, so it moves when it is filed differently. What is done to a group of a category, a tag or an account is about
just those rows, as for ticked ones: it makes no rule, though each choice teaches like any other. Such a group is always shown in full, as an action may not change rows that nobody saw; only a merchant's is cut short.

**Transactions can be shown by category and by tag** (`RowFilter`). Both have to be true of the same line of a split payment, and only the lines that fit are added up, in the
group's total and at the bottom. That is how the lines of "You and Anna" open exactly what they are made of (`Owed.Shared`, `Sharing.Owes`). A split payment is a group of its own all the same, as an action on
a group leaves it alone. Income that is Shared is a group of its own, "Shared income", as it isn't divided.

**Investments are the user's own and have no tag** (`CategoryTree.HasTags`), as transfers have none. Inside they are Private whatever is stored, a rule or a category says, so that every total, list and the
report agree. No screen offers a tag for one. Moved to a cost, a payment gets the tag of its category (`Workspace.CommitDecision`).

**"Spending by category" is one control** (`SpendingTable`), on Summary for a month and on "You and" the partner for the month shown there, of every kind of shared or one (`Owed.ByCategory`), and on an event's page (`EventSummary.ByCategory`), where money that came in, such as a friend's share, is among the categories and
takes away from the total.

**Transfers can be shown between two accounts or banks only** (`TransferSides`), whichever way the money went. A side without its statement is known by the number that the
payment names. The choice counts only in Transfers, where its buttons are, and See summary is then about just the rows it leaves.

**There is no button to accept a review: See summary does it** (`ReviewPage.OnSeeSummary`), without a message, and Undo takes all of it back. While it would confirm suggestions it says so, "Confirm suggestions and see summary", and the line beside it says how many. Finished rows stay in
"Needs review" until then (`Workspace.InReview`, kept on this PC), so the user can still change them. What is only suggested is confirmed as it is shown
(`LedgerRow.IsGuessToAccept`), so a row that looks right needs no click. Leaving Review in any other way confirms nothing, as the user may not have looked at the list. Rows
without a category, and what may be a transfer or an investment, wait for an answer of their own. A group's buttons are about the rows that are left there, and do nothing before Apply.

**See summary and Approve are only about the list that is open** (`ReviewPage.InScope`): what is done, suggested and to decide adds up to the rows it shows, and "Needs review" counts
the last two (`ReviewPage.Waits`), also a suggestion that the app became sure of after the row began to wait. Finished rows
under Transfers stay there until See summary is pressed there. Suggestions under Transfers are never confirmed by it, only by Approve, which is shown there alone.

**Review opens as it was left** while the app runs (`MainWindow._review`), and what another page opens it with (`ReviewRequest`) doesn't change that. Only
"Open Review" after an import starts afresh. The month is the app's, so one picked on Summary holds here too. "Needs review" is there only while something is left: it goes off by itself
and comes back on with a month or a tab that has something (`ReviewPage.ResumeReview`). While only finished rows are left, it says "Reviewed" and how many. A row that the app asks something about counts as one (`OwesText.IsOpen`), and the page says when what is left is under Transfers.

**A transfer whose two sides were imported is one line in Transfers** (`TransferSides.Once`, `ReviewRow.Other`): the side the money left, with the account it went to, and counted
once. Both rows stay in the data. A transfer category is given to both sides, any other only to the one it is about, or the two would cancel out and the payment count nowhere. What is about one
side, such as the bank's line, a split or a wrong pair, is done after "Show both sides". Search and History still list the bank's rows.

**What is kept of the From and To lists in Transfers are the accounts without a tick** (`HiddenSides`, on this PC only), so one that is new is seen. A
transfer hides when either of its sides is hidden. Each side is an account, only a bank, only a number, or "Not known" (`TransferSides`), and never matches another by being
vague. The page always says how many are hidden, what another page or a shortcut opens is shown in full, and nothing is done to rows that are hidden (`ReviewPage.Seen`).

**Taking a merchant out of a rule isn't a new decision** (`Workspace.TrimRules`): the
rule keeps the time it was saved, or it would outrank every choice made since about
the merchants that are left.

**Filing a merchant's rows alike saves a rule only when it fits that merchant alone**
(`Workspace.FileAlike`, `Teaching.ExactRule`). "QUIBBLE 1" would make one for
everything that starts with QUIBBLE. Otherwise, and for a merchant the user files
in more than one way, each row gets a decision, which is learned from as well.

**The model works in the background** (`BackgroundSorter`) and never holds the user
up. It looks again at what is open before each merchant; don't hand it a fixed
list, or it keeps asking about what the user has just filed.

**Import shows the model at work whether or not files are listed** (`ImportPage.ShowOtherSorting`), and "Review transactions" empties the list only when the model
isn't still being downloaded for these payments. Then those files go before the next ones come in (`RemoveReviewed`).

**The model runs in a process of its own** (`ModelProcess`, `ModelRunner`), as a crash in native code can't be caught: it
is this same program started with `--model`, and all of Foundry Local stays in it. The app asks through `ModelClient`,
starts another process when it stops or hangs, and leaves a merchant that stopped it twice (`ModelRetry`). Unloading the
model ends the process. Nothing in it may touch the database or `Problems.Log`, which are the app's.

**A payment the user left out gets no row at all** (`Workspace.SetLeftOut`), so no total, export or list has to know about it. It
stays stored, or importing its statement again would bring it back, and what is said of it holds for both of Revolut's layouts.
Only what the statements cover (`Workspace.Imported`: how far they go, which accounts are the user's) still counts it. History's
Accounts view says how many are left out, as an account's change then differs from the bank's.

**Every edit goes through `Workspace.Commit`**, which makes it undoable and
synced. Values carry a timestamp and the latest wins (`StateStore`), so changes
from another PC can be applied in any order, any number of times.

**One Undo for the last 20 changes, on every page** (`Workspace.LastChange`, `WorkspaceChanges.cs`). Whatever goes
through `Commit` is among them by itself; `CommitQuietly` is for what isn't the user's own change: suggestions,
imports, questions turned off and simple settings. Give every change its words with `Workspace.Describe` (a `DoneBar` and a
row's message do it), and tidy up in `Workspace.Undone`, as any button can take a change back. Undo goes by value: what says
something else by now, such as from another PC, stays, and the message says so. What is put back keeps the change's place in time, so something another PC said after it
wins even when it arrives after the undo. `UndoTests` takes random series of
changes back one by one; add new kinds of change there.

**The SQLite file never goes into OneDrive.** Each PC writes numbered change
files into its own subfolder and never touches them again (`SyncFolder`), so no
file has two writers.

**A PC combines its own small files once there are 20** (`SyncJob.Combine`), as a new device has to fetch each one. The new file holds just what they said (`Merge`), so who has them finds nothing new in it. They go a day later
(`RemoveCombined`), and only those whose every change is in the new file as it is in the folder then. Should that one be gone while some of them are too, the PC writes all it has again. It waits while old files are removed
after the encryption changed, and a reset or another key ends it. `CombineFilesTests` runs devices in random order, with files that arrive late: run it with many seeds (`COMBINE_SEEDS`) after any change here.
`CloudMirrorTests` does the same with iPads, where what the sync removes also has to go from OneDrive.

**Windows doesn't tell of every file that OneDrive brings**, so `SyncService` doesn't rely on the watcher alone: it looks every 15 seconds for names that the
last sync didn't see (`SyncFolder.HasNews`), which downloads nothing. A file that is there but can't be read yet is tried again after 10 seconds, then less and less often.

**The sync folder can be encrypted** (`SyncEncryption`, AES-256-GCM, the key wrapped with one made from a passphrase). A note in
the folder, `encryption-*.json`, says with which key, and the one with the highest number counts. Rules that keep it safe: a PC that can't open the
folder, or finds encrypted files without the note, writes nothing there. Files that are readable again need proof from somebody
who has the key. Without that the user is asked. What was seen in the folder still counts when OneDrive shows it no longer
(`syncAhead`), and a file that isn't there in full is never taken for an old one. Data goes
to a folder with no note about encryption only after the user was asked (`SyncFolder.IsHeld`). Switching writes everything anew, and the old files go only ten minutes after that was sent, and only those this PC has taken in.
Whatever changes a file in the folder goes through `SharedFiles`: on an iPad and a Mac the system passes it on to OneDrive only then (`apple/App/SharedFolder.swift`).

**An iPad can't choose a folder in OneDrive**, as OneDrive doesn't hand one over, so the app signs in with Microsoft itself (`apple/App/OneDrive.swift`) and may use its own folder in Apps only. `SyncFolder` knows
nothing of it: it syncs with a copy on the device, and `CloudMirror` says what to fetch and send. Always fetch in full, sync, then send, and don't sync when the fetch failed, or the copy may lack what another device wrote. Only a file that the
sync itself removed is removed in OneDrive, after everything was sent, and never because it isn't on the device. Files are fetched eight at a time (`OneDrive.atOnce`), as nearly all the time goes by waiting for answers, and the encryption's notes before them. What somebody waits for says how far it is (`Ledger.connecting`) and is patient with a busy OneDrive (`isWatched`). `CloudMirrorTests` runs a PC and two such devices with a network that fails: run it with many seeds (`FINANCETRACKER_SEEDS`) after a change.
In the trial version `--onedrive http://localhost:<port>` uses a made-up OneDrive.

A folder that was emptied and encrypted anew has a note this PC can't open while its own is gone: it asks for the passphrase then (`SyncJob.IsSetUpAgain`), as putting its own back would lock out the others.
What still arrives in an old file is passed on in a new one first. The passphrase is never kept; the key is, encrypted by Windows
for the account. `SyncEncryptionTests` runs three PCs in random order: run it with many seeds after any change here.

**A reset, or going back to a snapshot, replaces the data on every device** (`Workspace.Reset`, `Restore`, `SyncFolder.Replace`). Sync only ever merges, so this begins a new edition of the data (`Edition`), which each file says
inside and in its name. A device that finds a later edition drops all it has, its unsent changes too, and takes in only files of that one; files of an earlier one are never read again, whenever they arrive, and removed ten
minutes later. So a device that was off or locked can't bring anything back. What the file itself says counts, not its name, and in an encrypted folder only a file with the folder's own key may do this (`SyncJob.Receive`).
A device that never synced with the folder has no edition (null): its data joins what is there. Which one it had is kept for each folder it was in, so one that comes back follows a reset too. When none of its edition's files are there any more, as in a folder that was emptied, it sends nothing until the folder is chosen again.
`SnapshotTests` runs three devices in random order: run it with many seeds (`SNAPSHOT_SEEDS`) after any change here.

**All devices share the snapshots** (`SharedSnapshots.cs`), those of the user and those before an import. What is known of one, with a key of its own, is an entry in the state like any other (kind `snapshot`), so it is synced, encrypted and deleted
like the rest, and a new passphrase needs nothing more. The snapshot itself is a file in the folder's `snapshots`, encrypted with that key, which only going back to it reads, and which the device that took it puts there again when it is gone.
A reset or going back replaces everything but these entries. What the app keeps when the data is replaced is what one device had, and stays there. "Delete all snapshots too" leaves a note with its edition, so a device that was away drops all it knew until then. That note is about one folder only (`SyncFolder.Connect`), and can arrive after a later reset (`TakeReplacedBefore`).
`SharedSnapshotTests` runs devices behind a slow cloud: run it with many seeds (`COMBINE_SEEDS`) after any change here.
On an iPad their files stay in OneDrive (`CloudMirror.IsSnapshot`), and the app fetches one only to go back to it. Whether the folder has one is asked with `SharedFiles.Exists`, never `File.Exists`.

**A snapshot is also in the database of the device that took it** (`Snapshots.cs`). Each is the whole state with its stamps, and receipts are there once for all of them. Before any replacing, here or
from another device, the app keeps one by itself, for 30 days. It also takes one before the first import of a day that brings something (`Workspace.KeepBeforeImport`) and keeps the latest six of those, however old, as people import once or twice a month. What is of this device only isn't in one. The month that the trial exported stays as it is, whatever is replaced. After it nothing of before may be shown or undone:
`Workspace.Replaced` tells the window, which closes every page, and sync waits with it while a dialog is open. A box that saves when it is left uses `Ui.SaveOnLeave`, and work in the background compares `Workspace.Generation`, or what was
begun before would go into the new data.
On an iPad and a Mac every question says which generation its screen shows, and `Bridge` refuses one about data that was replaced since, so a page needs nothing of its own for this. `Ledger.startAnew` closes the pages
first and only then goes by the new one. What another device replaced waits while a sheet is open (`SyncNow`). `IsEmptied` has a button there, as nobody can choose the same OneDrive folder again.

**The setup says when the chosen folder has data already** (`SyncFolder.Look`), before anything is connected. It goes by names alone, so OneDrive downloads nothing for it, and looks
again every few seconds while the step is open. Finding nothing is never said, as OneDrive may only not show it yet.

**The setup asks nothing that was answered on another PC** (`FirstRunPage._isAnswered`): with payments in the data, that PC's setup was finished, so only the AI model is left, which is a choice of each PC.
Without any, the steps are shown with what is known filled in.

**The database on the PC can be encrypted too** (`DataFile`, SQLite3 Multiple Ciphers). While the note `data.key` is there, the database
it names (`data-*.db`) is the data; without it, `data.db` is. Whichever way it is switched, the new database is written in full first and
the note changes in one step, so a stop halfway leaves one that counts, and `Open` removes the other. An encrypted database without its note is an
error, never an empty start. The key is random and the passphrase only opens it, so a new passphrase rewrites the note alone. Windows keeps the key too,
unless the app is to ask at every start (`Kept` is null then). There is one passphrase and one switch for the data and the sync folder, also in the setup: `DataEncryptionDialogs.TurnOnAsync` encrypts
both, and whichever passphrase is entered for the folder opens the data from then on (`FollowAsync`). The note says which of the
folder's keys that was for (`SyncKey`), as the two can still come apart. `data.switch` is there only while the database is switched: without it, a readable
database next to an encrypted one is an old copy that couldn't be removed, and never the data. Nothing of the user's may be written to the app's folder outside the database, or it would be
readable there. Use `Microsoft.Data.Sqlite.Core` only: the full package brings a SQLite without encryption.

**Three ways open the encrypted data** (`DataFile.Way`): Windows Hello, the passphrase, or Windows without asking ("Windows sign-in" on screen, which always says what it doesn't protect from). The strictest that works on the PC is
preselected. The passphrase always works too. With Hello the key is encrypted with what Hello signs (`WindowsHello`, `HelloNote`), so
there is nothing to open it with until the user has confirmed; never turn that into a yes or no with the key kept elsewhere. It needs the same signature every
time, which is checked when it is set up. A new Hello PIN can take its key away, and then only the passphrase is left. Windows asks only after the user pressed the button, never by itself at the start or after a lock, as its question doesn't say which app is asking. Never let a test show Windows' own question: use `FINANCETRACKER_SIMULATE_HELLO`.

**Locking hands over to a new process** (`AppLock`), as only that is sure to leave neither the key nor a payment in memory. The window goes at once. While something is
half done (`WhatIsGoingOn`: a dialog, the model, sync, an import, something typed), the old process stays, hidden and with the data open, and tries again every few seconds. A new
kind of work that must not be cut off has to be added there, or hold it with `AppLock.Hold`. It also stays, for 12 minutes at most and not when the PC goes to sleep, to send what waits and to remove the sync folder's old files after the encryption was changed (`IsFinishingSync`), as another PC may wait for that. Only where opening asks for something is there a lock. Undo's list doesn't survive it, as with closing the app.

**Changing the passphrase, how the app is unlocked, or turning encryption off asks for the one in use** (`EncryptionDialogs.Confirm`), except where Windows opens the data without asking and only the data is turned off. Somebody who forgot it
chooses another, empty folder: all of the PC's data goes there, so nothing is lost while one PC still has it.

**Another PC may run a newer version.** What this version doesn't know stays in the
store untouched. A rule with a field, operator or condition it can't check is
switched off rather than run without it (`AppRule.NeedsNewerApp`), since it would
match too much. When adding something to a stored record that this app writes back
whole, give it `[JsonExtensionData]` like `AppRule`, or an older app drops it.

**Transfers and Investments are never filed on a suggestion alone**
(`Suggestion.IsOnlyAHint`). It would take a real payment out of spending
unnoticed. The row stays without a category, and offers the guess like any other. Only a likely transfer has a
question on its row. Any other guess is confirmed by See summary, together with the rest, or by "Mark as reviewed" in the row's menu.

**A row without a category offers up to three with one click** (`OfferedCategories`, `ReviewRow.Guesses`), the same that stand first in the category list: what the user chose for the
merchant before, what the user's rows with a word in common are filed as, and for a person what payments to at least two other people were for. Each says why under the mouse. Where nothing speaks for a category there is none, and
nothing is made up to fill the row. The model isn't asked for more than its one answer, as that takes 10 to 15 seconds a payment on a laptop. A click is the same as choosing it from the list, and is learned from in the same way.

**"To investment account", as Revolut writes it, is Securities without a rule** (`LedgerBuilder.FileInvestmentAccount`), and "From investment
account" too: the whole text and nothing else, after rules and what the user did before. The money counts once, as the parser
leaves the investment sections out. Should those be imported one day, this has to become a transfer.

**An account for investing is one the user marked, by its number, with a category** (`InvestingAccount`, `LedgerBuilder.InvestingAccount`). Nothing goes by a bank or its wording. What goes there from another
account counts in that category and what comes back is subtracted. Every row of the account's own statement is neutral: purchases, fees and dividends too, so the totals are the same with that statement and without
it (`InvestingAccountTests`). It beats the rules, but not what the user said of a row, except a transfer they accepted before they marked the account. Money that is invested by way of a second account needs both marked. Such rows teach
`Habits` nothing, and pair only with each other. A number that several accounts share, as Revolut's pockets do, can't be marked.

**Money on its way to savings is a transfer** (`LedgerBuilder.FileMovesForSaving`). A rule for "for child savings" fits both sides of a move between two of the user's accounts. When it files both alike they become one transfer,
which changes no total, as they cancelled out before. A side whose rule says something else still counts, so savings into an account with its own statement stay. Money that arrives with such words from the user's own account or name, without its other side, is a transfer
too, unless the same savings went to that account before: then it is money back. Where the user made one side a transfer, the other becomes one too.

**Import suggests which accounts to mark, and never marks one by itself** (`InvestingHint`). It goes by general words in what the payments say, never by a bank or its products. Most of an account's own payments have to
speak of investing, and shares are bought there or the money that comes in is meant for it, so the everyday account that only sends money there isn't suggested. An account without a statement needs all payments to it to say so. A "No" is kept by the
account's number for every PC, and taking the mark off an account counts as one. When adding a word, try it on real statements: everyday accounts must stay out.

**Wherever a list shows an account, it is an `AccountName`**, which has the icon of an account for investing in front (`LedgerRow.IsAccountForInvesting`). In a sentence `AccountName.Spoken` says so where it matters.

**The user's name files a transfer only as a last resort** (`OwnName`, `LedgerBuilder.FileOwnName`): when no rule, choice or
past choice covers the row, and the other side is the whole name and nothing else, in any order. A relative, a company with the
name in it or a first name alone never counts. Setup asks for the name, and Import does while there is none. Banks can write it
differently, so there can be several (`Workspace.OwnNames`), each a setting of its own.

**Money back from a shop goes into the shop's spending category**, not Income
(`CompiledRule.MatchesRefund`). Only where no rule matches the incoming row itself,
only for rules into Spending, and never for a rule on bank wording such as
"MOBILE PAYMENT": that coming in can be from anyone. The console app doesn't do this.

**An event is a label on payments, never a total of its own.** It changes no category,
tag, date or monthly figure, and everything about it (dates, total) is worked out from
its payments (`EventSummary`). Only the user puts a payment in one: no rule does, and a
past split is offered without its events. Transfers can't be in one, which
`LedgerBuilder` sees to, not only the screens. A payment keeps naming an event that was
deleted or merged, and `EventBook.Resolve` says what that comes to, so undo and a change
from another PC both work without touching the payments. Which event a
row is in is one stored value (`EventNames`: one id, or one for each line of a split), never
part of the split itself, or undoing one change would undo the other.

**Repeat payments are worked out, not stored** (`RepeatPayments`). What is stored is the user
saying of one payment that it repeats, or doesn't (`Assignment.Repeats`), which counts for the
whole run the payment is in, so it holds for later payments and when a price change joins two
runs. A missing payment only counts against a run, or means it stopped, in a month its account has
data and once the account's statement goes past the date: after a week it is "not seen", and
after a second one "ended". What the user says about a run as a whole (it ended, it goes on,
it is a bill) is on its latest payment, so a new payment brings an ended one back by itself.
Names joined as one service (`Workspace.SameService`) count for this page only, not for rules
or Review. Subscriptions are told from bills and commitments by category, unless the user
moved one. Try changes on years of random
shopping too: with enough purchases some equal amounts are a month or a year apart by chance.

**A graphics card is looked at before anything is downloaded** (`GraphicsCheck`): the graphics versions of the models calculate with 16-bit numbers, which cards such as a
GeForce 1050 Ti can't, and those fail only at the first question. The fastest card is the one that counts, as WebGPU takes that. So one short question follows each download too (`ModelService.TryOutAsync`). Where the card can't, or there is none, the
app uses the version for the processor, a download of its own, and says beforehand that it is slow. Only an error that says the device can't is remembered, until the card, its driver
or the app is another one; any other error can pass. AI is disabled only where the processor can't run it either, and only until the app is closed.

**A plain word in a merchant's name beats the model's guess** (`PlainWords`): it filed a "Carwash" as event tickets and Estonian "Toidukaubad" (groceries) as clothing, though that word is in the prompt. Worked out by the
builder and not stored, so it also puts right what the model said earlier, works without the model, and the model isn't asked about
those rows. Only words that mean one thing and big chains that sell one, and only as a suggestion below every rule and choice. They are not in the
prompt, as each change to that means measuring all models again.

**What the model is asked about, and what becomes a suggestion, is in Core** (`ModelTurn`), the same for every app. What the user's other payments of that merchant say counts (`HistorySuggester.SuggestSame`), and of one whose name has the other whole in it ("Benu", "Benu Apteek"), where the model has no answer: never for people, and only
where they are all filed alike. A brand can still sell different things, as Ikea does food. Any other word in common with
another merchant is only offered on the row, as See summary would confirm it. The model isn't asked about a payment to a person that says nothing but the name, and one person's payments with different descriptions are
asked about apart (`ModelSubject`).

**The AI model's answers always need review.** Measured on a real month with no
rules, Phi-3.5-mini got 51 of 122 spending rows into the right category and
called nearly all of them certain, so its own confidence is never used
(`ModelPrompt`). Larger local models did little better: Qwen2.5-7B was best with
62, at more than twice the download. Showing it the user's own filing of other
merchants and a list of shop words took Phi to 71, level with Qwen (70). The examples come from the
user's database at the time of asking; the list in the repo holds general words
and big chains only. Measure on real rows again before changing the prompt or the
model. It runs through Foundry Local with the WebGPU provider: 27 MB and any
maker's graphics card, against 2.3 GB for NVIDIA's own.

Settings and the setup offer only models that were measured with the current prompt
(`ModelService.Choices`): Phi-3.5-mini 71, Qwen2.5-7B 70, Phi-4-mini 66 of 122.
Mistral-7B fails on it and Qwen3-8B never gets to an answer, so measure a model
before adding it, and all of them again when the prompt changes.

**The sentences on Summary are facts by fixed rules** (`MonthSentences`): no praise, no blame,
no advice, and none that compares a month whose statements aren't complete
(`MonthSentences.IsComplete`). What is worked out is in Core and tested there; the words are in
`SentenceCard`. With Shared or Private chosen only spending is filtered, as income and
investing have no tag: `MonthSummary.Spending` stays that of everything, and
`SpendingByCategory` is the part shown. A difference is said as an amount, as a large percentage can be of very little money.

**A rule that files payments goes by the words, not by the bank**, so the templates and built-in rules name none. Something more
specific goes above it instead, as a car loan does above the home loan. Only the parsers, and what depends on a bank's format, know banks.

**Where a merchant goes different ways, the very same amount goes the way it went in an earlier month** (`Habits.SameEveryMonth`), and that
beats what is most frequent: one insurer can have the car and the home. Only for an amount that comes once a month at most, and never against a rule
the user wrote. A new amount between two known ones that are close waits for review. The template's insurance rules need a word that says what
is insured, as an insurer's name doesn't.

**No default group under Spending should normally take more than about 30% of it**, so that the shares in Summary say something. That is why
"Home loan & rent", "Utilities" and "Home" are three. It is a guide for the defaults only: the app shows each group's share and judges nothing.

**"Money in and out" shows up to six months and follows the page's choices** (`MonthsInOut`). What went out is set against the income in words only
where every amount is the user's own. The biggest change needs both months complete, and isn't told when the card above says it of the same category.
The amount above a month is what was spent and invested together, and the card says so, as it isn't the figure on Spending.
Checks that pass aren't shown.

**How far a statement goes is what the bank says, where it does** (`StatementParseResult.Until`, `StatementCoverage`): the period in
Revolut's consolidated statement, and that or the closing balance's day in CAMT.053. In the other formats it is the last payment, and an account may
be quiet at the end of a month for as long as it was before, up to a week. The card on Summary names the accounts that stop earlier, and is
hidden when there is nothing to compare the month with anyway.

**A shared cost is divided at the ratio of its own date** (`Sharing`). Ratios are fractions
with a date they apply from, and nothing before that date may change, so a correction to the
first one is its own action. The user's share is rounded to the cent and the partner gets the
rest. No share is stored: `Workspace.RowsAs(mine)` gives rows whose parts hold only the user's
share, with `LedgerPart.Whole` for all of it, so every total counts one way or the other without
knowing about ratios. Only spending is divided. Summary and History open with whole costs (`CountChoice.IsWhole`),
and the report goes by the same choice. Net is always worked out from the user's share, and says so and how, as the other cards show whole costs. The report says which it is in `Counted as` and adds the columns `Ratio` and
`Whole amount` only when a ratio is set.

**"Change…" opens the latest ratio as it is set, with its date** (`SharingDialogs.ChangeAsync`), so what was saved can be seen, and the date alone can be corrected. A new share
from a date on is a choice of its own there. The first setup asks for no date.
It opens with half each (`Workspace.SuggestSharing`) and an empty box for the partner's name, which may stay empty.

**Settings is a first page with six lines, and six pages under it** (`SettingsPage.All`, `Views/Settings/`). Each line says how things are (`SettingsGroup.Status`). The pages are pages of `MainWindow` ("settings.data"), so Back and Alt+Left work, and what
points at a setting from elsewhere opens its page. A new setting goes into one of the six, as a `SettingRow`. One that depends on a switch is indented under it and absent while that is off, never dimmed. The lines are made once and only shown or hidden
(`Fill`), so the cursor stays on the switch. What the setup shows too (`SharingSettings`, `InvestingSettings`) has `IsSetup`. The words about what the AI sends stay in Sorting, also with AI off. Importing and exporting rules is in the ⋯ menu on Rules.

**Settings lists each account once, with one role** (`AccountRole`, `Workspace.RoleOf`, `SetRole`): mine, joint or for investing. Joint and investing are stored apart, joint by the account's name and investing by its number. One that is both counts
both ways and is shown as joint, with a line that says so. "For investing" isn't offered where no number tells the account from every other.

**The setup has a window of its own size** (`MainWindow.SetupHeight`), the same for every step so that its buttons stay in one place, and high enough for the longest without scrolling. Finishing it gives the window the usual size and empties Undo. Import fits the usual size (1280×800) without scrolling, also while the model is downloaded and with any number of banks (`BankTable`
shows five and "Show all"). Look at both after a change. A setup step is about one thing: a new question gets a step of its own.

**A payment's kind of shared is what the user picked, else its event's, else its category's,
else the usual one** (`LedgerBuilder.Shared`). Rules don't know kinds. A deleted kind says what
its payments became (`Sharing.Resolve`), so undo works without touching them. With one kind no
screen mentions kinds at all.

**What the user buys for the partner alone is a tag "For Anna"** (`Sharing.ForPartner`): Shared with a kind that is always there, isn't stored and has the ratio 0/1, so
every total, who owes whom and the report get it right without knowing of it. Its name follows the partner's. It is in `Sharing.Choices`, which is what a payment, a line of a split
and a category can get, and not in `Kinds`, which the user makes and whose number says whether screens speak of kinds. The export of shared spending leaves it out, as nobody shares it.

**What the partner paid for the user alone is "For you alone"** (`Sharing.ForUser`), the same the other way round, with the ratio 1/1. It is only for a `PartnerPayment` (`Sharing.PartnerChoices`), as what the user
pays for themselves is Private. It is stored as the payment's `kind`, with the value "user", and never as a ratio, so no change of a ratio or a kind touches it. In the totals it is Shared and counts in full,
as a whole cost and as the user's share. Every app that reads the data has to use the same value.

**Months at different ratios are compared at whole cost** in the sentences on Summary, or a new
ratio would read as if the user spent more.

**"You and" the partner shows one month, the app's own as on Summary** (`Owed.ForMonth`): what was owed when it began, what it added and what was owed at its end, so the
months join up into the one running balance. "By month", the messages above and what settling up goes by are about the whole count. The months are only those that are counted
(`MonthPicker.Among`), and the nearest is shown for another. What is owed now comes first in every month, as that is what "Settled up" is about, and an older month says below it what was "owed" at its end. A new payment of the partner starts with the last day of the month shown,
or today while that isn't over.

**Transactions, Summary and "You and" the partner can show a year** (`AppServices.IsYear`, `MonthSummary.ForYear`, `Owed.ForYear`), always the one that the app's month is in. A year is its months
that have data, added up, and the page names them unless there are twelve. It is compared with the year before over the same months, and only when all of those are known. The goal for investing counts for
each month with data. What is about one month, the calendar and the sentences, is left out. In the trial a year on Summary goes back as far as History does. The page about the two has no
such limit, as its balance and "By month" are about the whole count anyway. Transactions show every month together only for what another page opens, and after an import that has something
to review in more than one year (`ReviewPage.EveryMonthByMerchant`). Otherwise that is what Search is for.

**Who owes whom is worked out, never stored** (`Owed`): from the shared payments of the user's own
accounts, what the user typed in that the partner paid (`PartnerPayment`), paying back and the
marks that they settled up, from a starting day on. Only the user's statements are ever imported,
and no text may suggest importing the partner's. A joint account's payments stay Shared and count
in Summary, but nobody owes anything for them. Other currencies and payments without a tag are left
out, and the page says so.

**The top line of a split gets what the other lines leave** (`RowDialogs.SplitAsync`), so nobody works out the rest and the lines always add up. It
can't be typed in, and there is no split while nothing is left for it.

**Notes and files say nothing about how a row counts** (`WorkspaceFiles`). A note is a field of its own beside the choices about a row, and a file a
record that names its row, so two PCs can each add one. What is in a file is in the database (`StateStore.Content`), so it is encrypted, synced and undone
like the rest, but it is never kept in memory: read it with `ReadFile`. It is written before the record, and not as a part of the change that Undo keeps.
A file taken out is emptied a week later, and one whose record never arrived isn't touched. A PC that has the file back sends its contents again when another PC emptied it (`StateStore.Apply`). Only kinds that Windows doesn't run
are taken or opened (`RowFile.Kinds`), as one can come from the sync folder. To open one the app makes a read-only copy in the folder for temporary files
(`FileCopies`), which goes when the app closes. The month's report has the note in `Notes`; the shared export has neither.
What goes to the sync folder is cut into files of about 8 MB, and about that much is taken in at once (`SyncResult.IsMore`), so sync until there is no more.

**Paying back is not a category.** The row gets no parts (`LedgerRow.IsPayingBack`), so every total
leaves it out by itself; code that reads `Parts[0]` has to allow for that. It beats every rule and
category. The partner's name at the bank is enough only once the user said "Always", as that takes
money out of income unseen. A payment with the description of an earlier one that the user filed as income or spending goes the way of that one
(`LedgerBuilder.PartnerLikeBefore`), without the question and also with "Always": the partner's part of the rent isn't paying back. Any other description is still asked about. In the report it is in Transfers, as every row there needs a category.

**Money from the partner is asked about, not filed** (`Sharing.IsLikelyPartner`): the name the user confirmed, or money coming in from a
person who has the partner's name. That is so for one filed as a transfer too, as the partner's account isn't the user's own. It is asked whether or not who owes whom is counted (`Workspace.AsksPayingBack`), and such money is never offered as a transfer. A repayment just after
the count starts is often for the month before. That isn't a special kind of repayment: it was owed at the start, so the message offers the starting balance.

**A transfer without its other side is only a warning where a statement can be missing** (`LedgerRow.IsSideMissing`): not for a pocket or
fund within Revolut, not for the partner, and not once the user filed or accepted it. `IsOneSided` still says that there is no other side, which is what pairing goes by.

**The count can start in the setup, before any statement says the currency.** A start with nothing owed stores an empty currency and goes by the one the statements bring, which is stored at the next start of the app (`Workspace.SettleOweCurrency`); an amount owed keeps the one the user picked with it.

**What the partner paid is in no statement**, so it is not in `Workspace.Rows` but only in
`RowsAs`, which the totals use (`LedgerRow.Added`). It is left out of accounts, Review and the
count of transactions.

**A double click on a payment in Transactions or on an event's page, or "Details…" in the menu of any list of payments, opens all there is to know of it** (`DetailsDialog`). A double click on a
button in the row, such as the category, doesn't. The category, tag, event and split can be changed there, through the same code as in the list (`RowChanges`), so the dialog and the page behind it show what comes of each. All of it, with the note and the files, is one change (`Workspace.Gather`), which
Save keeps and Cancel, Esc or closing the app takes back. Until then nothing goes to the other PCs (`SyncService.IsHeld`). Windows shows only one dialog at a time: what needs one of its own, such as a split, closes this one and brings it back after. It is only filled anew when something about the payment changed, as a list
that is open in it would close. The two sides of a transfer on one line have one dialog, with each bank's own line, and it goes on about one side when only that was filed as something else.

**The bank's own line is taken apart when it is shown** (`BankLine`), with nothing more stored than the line: the parsers only take files with the columns they know, so their names are known here too,
also for old payments. LHV's are in English whatever language the file has. A format that the user described has its header. When a parser learns new columns, add them there. XML is indented, with colours.

**"Add a transaction" starts with Paid, and offers Shared or Private only for spending in a category with a usual tag** (`TagChoice`, `Workspace.UsualTag`), set to that one. Only another choice is stored, so a payment left at the usual tag
goes with its category. Turning it from Paid to Received clears the category.

**What the user adds by hand, such as cash, is a record of its own** (`TransactionByHand`, kind `byHand`), always in the
account "Cash". Its category, tag, event and split are stored as for any row, and it counts everywhere a row does. An import never
looks at it (`_byHand`, not `_transactions`), so it is neither taken for a payment in a statement nor for a
duplicate of one. It says nothing about how far the statements go (`StatementCoverage`), or one cash payment would make a
month look complete and a regular payment look missing. Only these rows can be changed or deleted. A split one becomes whole when its amount changes, as the
lines wouldn't add up. Undo keeps the two together as well (`KeepWhatWouldNotFit`), and
where two PCs changed one each, the row waits for review (`LedgerRow.HasLostSplit`). A suggestion for one counts only while it says what
it said then (`Suggestion.For`). Cash from an ATM that is spent and typed in counts twice unless the withdrawal is a transfer, and
the dialog says so.

**One button, at the top of Summary, and one dialog export to Excel** (`ExportDialog`): the full report or shared spending, of a month, a year or any dates (`Period`), starting with what the page shows. The report is
the same for each, as its Summary has a column for every month. In the trial the dialog says what is free before anything is chosen, and `TrialAllowance.MayExport` decides.

**The export of shared spending is for two people to put together in Excel** (`SharedExport`): both export the same
workbook, and one pastes the other's payments into its empty sheet. The app never reads the partner's file. What the user
typed in that the partner paid is left out, as it is in the partner's own export. A payment in both counts once only when
one of them says it is from a joint account: two people can each buy the same ticket on the same day. The columns of the payments are a
contract with other people's versions of the app, so add only at the end. Its formulas may not use functions that need
Microsoft 365, refer to the lists by whole column and row number, as rows there get deleted and pasted again, and have to be tried in Excel
with two files.

**Search goes over every transaction of every month** (`RowSearch`), transfers and other currencies too, and Review's box
uses the same words (`RowSearch.HasWords`). What is asked of a category, a tag and an event has to be true of the same line
of a split payment, and only the lines that fit are added up. A saved search is a setting (`Workspace.SavedSearches`). One with a
condition this version doesn't know finds nothing, as without it it would find too much.

**A question's answer is worked out from the transactions, never said by the model** (`LedgerQuestion`, `Answer`). The model only names
a category, a shop or an event (`QuestionPrompt`); the time (`SpokenPeriod`), counts, averages, Shared or Private and what can't be
answered are read by the code, which also drops what the model names and the question doesn't. The model sees the question and the names of categories
and events, and no payments. The page always says how the question was understood and fills in the search form with it, so the
user can put it right: on 40 questions it wasn't tuned on, over a real year, Phi-3.5-mini with these checks got 31 right (23 with the checks alone), and
most of the others came out as another category. The other models weren't measured for questions. Measure on new questions again
before changing the prompt or the checks, as those used for tuning come out better (38 of 40).

**What the user invests outside the imported accounts is what they typed in** (`Workspace.InvestedOutside`, an amount a month
from a month on). It counts only on Summary, in the cards Invested and Investing, and toward the goal (`InvestingProgress`), never in Income, Net,
"Money in and out", History or the report: it never came into the accounts, so those would no longer add up. The goal is a share of income or an
amount (`InvestingGoal`), in one setting, so two PCs can't each set another half of it. Both
keep the currency they were typed in (`Typed`) and count only while the totals are in it.

**The calendar's shades go by the month's own quartiles and the flow's blocks share one
scale** (`MonthCalendar`, `MoneyFlow`). In the flow, categories can add up to more than the
spending when another one got money back, so the two ends of a link can differ in width.

**Review's columns share the room there is** (`ReviewLayout.Fit`): account and category grow with the window until the user
drags an edge (`ColumnEdge`) between two columns that share it, which is kept on that PC only. By default account stands behind category and tag, as it says the
same in most rows and the eye goes between description and category. It is also the first to give way when there isn't room for all.

**The user chooses which columns the lists show and in what order** (`Columns`, `ListColumns`), one choice for Review, Search and History, kept on that PC. The header and
every row are grids of their own whose parts say with `Columns.Key` which column they are, and `Columns.Follow` moves the parts. So never go by a column's
number there. A new column has to be added to `ListColumns`, to the header and every row of each list that has it, to `ReviewRow.TextOf` and to what `Fit` takes off.

**Categories are shown by name**, with those called "Other …" last, everywhere in the app (`CategoryTree.Children`). Nobody arranges them by hand:
dragging only moves one to another group. Only the four sections have an order of their own. What the model is asked lists them as they were added
(`ChildrenAsStored`), as it was measured that way.

**What can be clicked and doesn't look like a button, such as a line of a list, has `LineButtonStyle`** or a style made from it: under the mouse the usual button only gets a little
lighter, which nobody sees on a light page.

**Call `UpdateLayout` before `ScrollIntoView` when rows may have been added**, not only after it. WinUI can crash when it scrolls to a row it hasn't made yet and one was added since the list was laid
out. To go to the top, move the list's `ScrollViewer` (`ReviewPage.StartOver`).

**A text that is cut off shows all of it under the mouse** (`WholeText`), wherever it is and only when it's cut off, so a new text needs nothing for that. What opens above the window by itself, such as a flyout, has to
call `WholeText.Follow`. Never keep the text itself anywhere. Don't give a text a tooltip that only repeats it.

**A click anywhere on a line that can be ticked ticks it**, as in "Find payments by date". Let the box take the line's width, or put the line in a `LineButtonStyle` button that Tab skips.

**A search box shows its X while something is typed in**, also without the cursor (`ClearButton`). An `AutoSuggestBox` with a search icon has it by itself. For a `TextBox` call `ClearButton.Keep`.

**A dialog opens with the cursor where typing starts, and Enter confirms.** WinUI puts the cursor in the first thing that Tab gets to, after `Opened`, so focusing a box there does nothing. What stands before
the box and isn't chosen first gets `IsTabStop = false` until the box had the cursor, as the icon in `CategoryDialogs.AddAsync`. Only a dialog that deletes or turns something off with nothing typed has Cancel for Enter.

**A category that only repeats its section is never shown** (`CategoryTree.RepeatOf`): Income under Income, Investments under Investments, Transfer under Transfers. The data and the Excel report have the level, so on
screen use `ShownChildren`, `Path` and `PathInSection`, and add to it when the user adds to the section.

**The category tree is one list that is updated, never filled anew** (`CategoriesPage.Refresh`, `CategoryItem.Show`): with new items WinUI's tree closes what was open.

**By default a subcategory is Shared or Private as its category is**, without exceptions, so that what is ticked in the setup is what the user gets. An exception is for the user to make.

**Financial, with life and other insurance, and Taxes are Private by default; what the home and the car need is Shared** and stands there: Home insurance and Property tax under Home, Car insurance and Road tax under Transport. Travel insurance is under Travel and Shared like it. An insurer's name
alone is only suggested as Other insurance (`PlainWords`), never filed there by a rule. The tax office's name alone
never says which tax it was. Paying off a credit card is "Between own accounts" and has no category of its own.

**A category's icon is what the user chose, else its own default, else its category's, else a neutral one** (`CategoryIcons`). Only the
choice is stored. The library has only characters of Segoe Fluent Icons, Windows 11's own font, so check that it
has one before adding it. The others are drawn for this app: `tools/category-icons` has the drawings and makes the font of them, and the defaults use no emoji, as those are the
only colourful ones. The drawn ones and emoji need fonts of their own: set the icon with `Ui.IconFont` or `SetIcon`, or it shows as an empty box.

**Rows refer to categories by id**, so renaming or moving one touches no row or
rule. A default that is new in a version isn't added where the user has one of that name themself (`Workspace.WithoutDoubles`). A default's id is made from its first name: to rename one, change the templates and add it to `CategoryTree.Renamed`, or everybody gets
a second category. A name the user chose stays. The category "Private" was "Private debt", so its id says that still. In a question "private" is the tag and never that category (`QuestionPrompt.IsOnlyATag`). Category *names* must still be unique across sections: the Excel report and
the JSON files name a category without its section.

**Other currencies are converted for the totals only** (`Workspace.CountedRows`, `RowsAs`). `Rows` and `Tx` stay what the bank
says, and so does everything that shows or edits a payment, search, regular payments, who owes whom and the export of shared
spending. A total has to take its rows from one of the first two and filter on `Currency` of the row or part, never `Tx.Currency`: with `Rows` it
silently leaves the converted ones out. The bank's own value wins (`Transaction.BankValue`, Revolut's euros), then the
European Central Bank's rate of the payment's day, or on a weekend or holiday the last one before it. An older file gives a later day none
(`EcbRates.Find`), so a day's rate is the same from every file and two PCs can't disagree. Only the rates that are needed are stored, by the day of the payment
(`Workspace.UseRates`), so a payment without one is left out and asked about, and never counted at an old rate. They
sync, so every PC counts the same. Transfers aren't converted, nor a split's line that is one (`LedgerPart.Currency`): two sides at two rates wouldn't cancel out. The
report has converted amounts, with `Original amount` and `Original currency` as its last columns only when there are any. A payment without a rate has the amount 0 there.
The download happens only when the user presses Download in `RatesDialog`, never by itself.

**The app's month summary leaves Uncategorized rows and currencies without a rate out** and
says so on screen. The Excel report counts Uncategorized as Spending, so the two
differ while rows are still uncategorized.

**History adds up the same way as the month summary** (`HistorySummary`), and a test
holds the two together. A month with no rows has no data, which is not the same as
zero: it is left out of averages, and a year is compared with the one before only
over the months both have.

**History's Accounts view is the exception: it counts every row**, transfers,
uncategorized and other currencies too, whatever the Shared/Private choice, or an
account's change wouldn't match the bank's. It shows no balance, as the app only
knows what was imported. Only "Leave out events" takes rows out of it, and says so.

**A problem report may hold nothing of the user's** (`RunLog`, `Problems`). The app notes what it does in `run.log`
as it goes, as nothing can be written once native code has crashed; a run without `RunLog.End` counts as crashed. Note
only words from the code: never an error's message, a control's text or a dialog's title, as each can hold a merchant.
The user sees the whole report and sends it from their own email; the app sends nothing. An error nothing caught is shown
and the app goes on (`App.GoOnAfter`), which is safe because edits are stored as they are made. WinUI passes on only
the errors in its own events, so use `DispatcherQueue.Later` and not `TryEnqueue`, and `Problems.Guard` in a timer.
After a crash `CrashWatcher`, a second process, opens the app again.

**Closing the window ends the process at once** (`Problems.EndProcess`), after the last sync and `RunLog.End`. When Windows takes the
interface apart first, .NET crashes if it happens to clean up a control after that. So nothing can run after the window's `Closed`.

**The click test** (`ClickTest`, `tests/ClickTest/run.ps1`) uses the real app at random with invented statements, in CI and on
a PC. A run it fails says which seed and what was clicked last. When the app crashed on GitHub, the step after it
prints the code of every thread at that moment (`crash-details.ps1`, never for a PC, where a memory dump holds real payments). Whatever opens something outside the app, such as a file
dialog, has to answer by itself while it runs (`ClickTest.IsRunning`), or the test stops there.

Environment variables: `FINANCETRACKER_DATA_FOLDER` uses a throwaway database
(use it whenever you try something out), `FINANCETRACKER_SIMULATE_TRIAL=1` acts
as an unbought copy, and in Debug builds `FINANCETRACKER_CAPTURE` runs a list of
steps and saves screenshots (`Services/DebugCapture.cs`), `FINANCETRACKER_CAPTURE_UNLOCK` does so on the unlock screen,
`FINANCETRACKER_CAPTURE_THEN` in the process after a lock, `FINANCETRACKER_SIMULATE_GRAPHICS` (`able`, `tooOld` or `none`) stands in for the graphics card, and `FINANCETRACKER_SIMULATE_HELLO` (`1` or `cancel`) stands in for Windows Hello.

## iPad and Mac app

The same app as on Windows, in SwiftUI for iPadOS 26 and macOS 26, and not released yet. What **Windows app** says of the data, the rules, sync and the words on screen holds here too,
so a change of how something works goes into Core, where both get it. `apple` has:

- `App`: the Swift code, for both. What differs on a Mac is behind `#if os(macOS)`. On a Mac it says click where an iPad says tap (`Words`).
- `Bridge`: C# on top of Core, a file for each page, which works out what a page shows. Swift sends one question as JSON and gets one answer (`Bridge.Handle`, `Core.ask`), and works out no amounts
  itself. The tests `Apple*Tests` cover it on any system. Its `Sample` holds invented months.
- `Check`: answers `questions.jsonl` with ordinary .NET. CI asks the built app the same and compares (`.github/workflows/apple.yml`).

```bash
apple/build-app.sh osx-arm64|iossimulator-arm64 <folder>   # the trial version, without an Xcode project
xcodebuild -project apple/OffworldBudget.xcodeproj -scheme OffworldBudget -destination "generic/platform=iOS" build   # for an iPad, signed
```

The Apple team is personal and stands in `apple/Signing.local.xcconfig`, which git leaves out.

**The C# code is compiled ahead of time there** (NativeAOT), so nothing may make code while it runs. Each type that is read or written as JSON has to be in `CoreJson` or `AppleJson`, and a property with a default, or for what this version
doesn't know, needs `set` and not `init`, or its default is lost without a word. `CoreJsonTests` looks for that.

**What is for trying things is behind `#if TRIAL`** (`SelfCheck`), which the build for users doesn't have: `--sample --ready` starts with invented payments, `--go <page>` opens a page, and `--data <name>` uses data of its own.

**Suggestions come from Apple's own model on the device** (`AppleModel`, `Suggester`), so nothing is downloaded. What it is asked about, and what becomes of an answer, is `ModelTurn` in Core, as on Windows.

**On an iPad, what stands beside a page's list is no part of that page** (`sidePanel`, `besidePages`), as the details in Transactions. With two things that scroll in one page, the system picks by chance which of them the large title
follows, and changes its mind when the details open: the title goes over the list, or the top of the list trembles. Marking the list for it doesn't help, as that is such a change too. So use no `.inspector` there, and no `NavigationLink` or toolbar in the panel. Try a change with a payment opened by a tap
halfway down the list, and then scroll to the top, several times, as one good run proves nothing. Only the list in Transactions syncs when pulled down.

**An iPad asks for Face ID by itself, once each time the lock page comes to the front** (`Ledger.mayAskForFace`), as people expect there. Never after "Lock now", nor again when the question was cancelled. A Mac waits for the button, as Windows does.

## Non-obvious constraints

These were each found the hard way. Breaking them produces *silently wrong
numbers* or a corrupt file, not an exception.

**Transfer rows are written to a separate `Transfers` sheet** (split by section
at write time), and **every Summary aggregate is therefore a two-sheet sum**:
`SUMIFS(Transactions…)+SUMIFS(Transfers…)`. That is what makes re-categorising a
row across the boundary safe — the row stays on the sheet it was written to but
keeps counting. Never add a Summary formula that reads only one of the two
sheets; it will be silently wrong for exactly the rows the user moved.

**The Tagger must run after the Categorizer.** Tag rules match on the category
just assigned (`whenCategory`), so reordering the two passes silently makes every
such rule a no-op and dumps everything into `Untagged`.

**`TagRule` conditions are `whenCategory`/`whenSubcategory`, not `category`.** On a
category `Rule`, `category` is the *output*. Reusing the name would make
`rules.json` and `tags.json` look identical while meaning opposite things.

**Rules are first-match-wins, and ordering carries meaning.** Specific rules must
sit above general ones, in `tags.json` (subcategory rules above their category
rule) as much as in `rules.json`. Two live examples, both load-bearing:
- The `Investments` rules (`Kids savings`, `Pension savings`, `Savings deposit`…)
  all describe moves to the user's own accounts, so they must precede
  `Between own accounts` or the saving is swallowed as a neutral `Transfer`.
- `Credit card repayment (assign manually)` deliberately routes to
  `Uncategorized` and must precede the loan rules — SEB describes card
  repayments as `Krediitkaardi leping .../põhiosa/...`, so removing it files them
  as `Home loan & rent / Home loan`.

**Transactions and Transfers must each stay a real Excel table** (`TxTable` /
`TfTable`). The `Month` column is a
calculated column; that is what auto-fills it when the user inserts a row to split
a transaction. Without the table, Excel copies formatting but not formulas, the
new row's `Month` is blank, and the row silently disappears from the Summary's
per-month columns while still appearing in the Total column — so tests that only
check totals will pass.

**Never write structured references (`[@Date]`) via ClosedXML.** It produces a
workbook Excel refuses to open ("Unable to get the Open property"). Use A1-style
refs (`$A6`); they still register as a calculated column.

**Table names (`TxTable`, `TfTable`) must not equal sheet names.** Table names
share a namespace with defined names; colliding with a sheet name makes formulas
ambiguous. The tables are also the interface a future yearly workbook imports
(Power Query over `output\*.xlsx`), so treat their name and column set as a
contract: append new columns at the end, never rename or reorder.

**Summary uses generous fixed ranges** (`$G$2:$G$<n+500>`), not table refs, so
hand-added rows count wherever they land. `SpareRows` in `ReportWriter` governs
how far dropdowns and conditional formatting extend past the data.

**Never hard-code column letters in a formula** — derive them with `L(ColFoo)`
from the column constants. Inserting a column once silently pointed the
conditional formats and a dropdown at the wrong columns, and the workbook still
opened cleanly.

**`InvariantGlobalization` is on** in the console app and the tests, so `CultureInfo.GetCultureInfo("et-EE")`
throws at runtime. Parse locale-specific numbers with an explicit
`NumberFormatInfo` (see `SebCsvParser`).

**Revolut account names keep their currency** (`Personal Account (EUR)`). The same
account exists per currency; dropping the suffix merges EUR and USD into one
total.

## Format notes

**SEB** — flat semicolon CSV, `dd.MM.yyyy`, comma decimals, sign lives in a
separate `D/C` column. One file may hold several accounts.

**SEB, credit card** — the same columns, so the same parser. The account is the card's number with most of it hidden
(`Transaction.IsCard`), and one file has every card of the agreement. All the digits it shows are in the name, as two cards can end the same. Money back is a debit with a minus, so the amount keeps its
sign. The description holds the price and the town, which `Shop` takes off the merchant's name. The repayment isn't in the file.

**SEB, debit card** — one export can list a debit card's payments twice: in the account they are paid from, and in a section of the card's own, whose
number looks like a credit card's. Only the pair tells them apart (`StatementPairs`): same Archive ID, day and amount. Then the account's row
counts. Both are stored, so the two can come in separate files. A credit card's payments are in no account, so they never pair.

**LHV** — CSV or XML. The customer chooses the CSV's language and both separators, so
`LhvCsvParser` goes by the 16 documented columns and LHV's own account number, never by a
header text.

**CAMT.053** — the ISO 20022 XML most European banks export (`Camt053Parser`), for any bank;
LHV offers versions 02 and 08. Its opening and closing balance are checked. LHV's CSV and
both XML files carry the same reference per payment, so a payment is one row in whichever
format it comes: keep `Bank`, `Account` and `Reference` equal across the formats of a bank.
Where a bank's formats don't agree on that, `RepeatedStatement` stops the second file, since
it would count everything twice.

**Wise** — CSV or XML (CAMT.053), one file per balance, each currency an account (`Wise (EUR)`). `WiseStatement` makes the same rows of both: keep it
so, as Wise's own id (`Reference`) is what makes a payment one row in either. A fee is in the amount or an entry of its own (`FEE-<id>`), as the customer
chose, so it always becomes a row of its own. Then a transfer has the amount that arrives on the other side, and the fee is spending. The running
balance is only checked and never stored: money that Wise invests moves all balances from one export to the next, and a payment would look like another
one. The parser says "Top up" and "Transfer between own accounts" as the bank's category, which the rules go by. The two sides of a conversion have one
id and different amounts (`LedgerBuilder.Conversions`); the report leaves them one-sided, as they don't cancel out. Money sent through Wise without
touching a balance is in no Wise statement.

**A statement without payments is not an unknown file** (`StatementParseResult.Empty`): Wise gives one for each currency.

**Revolut** — a *report*, not a table: summary blocks, then one transaction table
per account/pocket, then fund/investment sections. An account in another currency says what each amount is in euros: in brackets after it,
or in a `Money in/out` column of its own before it. `RevolutCsvParser` is a state
machine that only imports the `Current Accounts Transaction Statements` section.

**Revolut, single account** — a flat table (`RevolutAccountCsvParser`). It holds the
same transactions, with less detail: booked on the completed date, amount minus
fee, `REVERTED` rows skipped. On a real month all 263 rows matched the
consolidated ones that way. Its rows have ids of their own (`IsBrief`) and are all
stored; `RevolutAccounts.Pair` works out which ones a consolidated statement
covers, and only the consolidated one counts. Anything that adds up stored rows
must leave the covered ones out, as `Workspace.Input` does. Revolut names a merchant differently from one export
to the next ("Shop", "The Shop"), so a row whose name finds no partner goes by date, amount and the
balance after it (`NamelessKey`), and so does a later export of the same layout (`TransactionId`). Never by the
name being alike, and only where both statements have the payment before or after it too and the balance didn't come
back that day (`BalanceTrail`): a double on screen is better than a payment gone unseen. Don't merge them at
import: two PCs can each import another layout while offline.

**Spiir** — what its users saved before it closed in June 2026 (`SpiirCsvParser`): a simple export, ten columns without a header line, and an
advanced one with a header, read by column name. Built from the rows of a forum post of 2021, never tried on a real file, so what doesn't fit is reported and
not guessed. Its ids aren't used, as only one of the two has them and Excel cuts them short, so a payment is the same row in both. Where the
bank's own statement has the same account and time, `StatementPairs` pairs the rows, as with Revolut's two layouts, and the bank's counts. The account is told by
its payments alone, as Spiir has no account number. The category it had there is only suggested (`SpiirCategories`), and rules don't see it: a rule for
"Hotel" would take "Fly & Hotel". Hidden payments, split ones and Spiir's comments and tags get no special treatment.

## Transfers

Money between the user's own accounts is the `Transfer` category — the whole of
the `Transfers` section — excluded from `Net` and tagged `Private` by default, so
it never reaches the family view.

Revolut pockets appear twice (leaving the main account, entering the pocket).
Both are imported so each account reconciles, and both are `Transfer`, so they
cancel. They are filed under `Between own accounts` like any other move, so
**a one-sided transfer to or from a pocket is the sign that pocket parsing broke.**

`TransferMatcher` pairs the legs (same amount/currency, opposite signs, different
accounts, within 5 days) and gives each pair a shared `T00x` id. Both legs always
survive — collapsing them would break per-account reconciliation. The matcher only
labels.

**An account number is proof, unlike an equal amount or the bank's wording.** SEB, LHV and
CAMT.053 name the account on the other side, and Revolut's consolidated statement gives its
own number. A row that names an account whose statement was imported too is filed as a
transfer without a rule (`OwnAccounts`, `RowSource.OwnAccount`), after the user's rules, as
a move to savings can be an investment. Its other side, in a statement that names nobody, is
filed along only when a single row can be it. An unknown number proves nothing: some banks
send money on through an account of their own.

**A credit card's repayment is proven by its amount, never by the wording** (`CreditCards`). Once the card's statement is imported its
payments are the spending, and the repayment would count them again. The bank takes a calendar month's total over all cards, fees
included, early in the next month, so a repayment that is exactly that is a transfer, and beats the rules, which were written for
a card without a statement. The card's statement names no agreement: repayments of two agreements are never added up, and where two could
be the one, neither is taken, also when several of one add up to some of the cards. It never pairs: its other side is the payments themselves (`LedgerRow.RepaysCard`). One that doesn't
add up needs review, also when a rule filed it, as a transfer too. Interest names the same agreement and is spending. One for a month without any card payments is left to the rules, as nothing counts twice then. What the user filed as spending by hand stays too, and Summary says it counts twice. Money put on Revolut with
the card is a transfer only when the same amount came in there by card within a day, and as many times as it left (`TopUps`), as it can
be a friend's account. Rows imported before the app knew cards are put right as they are read (`SebCsvParser.AsCard`), and a card's row
keeps the id it had then (`Before`).

**Only `Transfer` rows are eligible to pair, and that restriction is load-bearing:**
a single month can hold two unrelated payments of the same round amount (e.g. a
savings withdrawal and a holiday rental). Widen the candidate set beyond
`Transfer` and they match each other.

**A generic bank description is not proof the money stayed with the user.**
`Mobile payment` is SEB's label for any phone-initiated payment; paying a friend
reads identically to moving money to your own account. That rule therefore also
requires the user's own name via `regex`. Filing a real payment as a `Transfer`
drops it out of spending *and* the family budget silently, whereas failing to
match leaves it `Uncategorized` and visible — always prefer that direction. Apply
the same suspicion to any new rule keyed on a bank's generic wording.

The window exists because banks book the same transfer on different days (one bank
can credit a transfer a day or two before the other settles it). Widening it mostly
buys false pairings between unrelated round amounts.

Identical amounts moving between the same accounts within the window pair
arbitrarily (nearest date wins). Aggregates are unaffected; only which `T00x` links
to which is.

## Verifying changes

**Reconciliation invariant:** each Revolut account's parsed transactions must sum
exactly to its stated closing minus opening balance (from the summary block at the
top of the export). Check with `--dump-csv` and summing by account. This is what
caught the EUR/USD account-merging bug. SEB exports carry no balances, so only the
row count can be checked.

**Tag partition invariant:** every transaction carries exactly one tag, so for any
category row in the Summary, `Shared + Private + Untagged` must equal `Total`, and
the per-tag spending rows must sum to total spending. If they drift, tagging is
double-counting or dropping rows.

**Transfer invariant:** matched pairs cancel by construction, so the Summary's
`One-sided transfers` figure must equal the `Transfers` section total exactly. If
it doesn't, the matcher paired rows it shouldn't have. A leg that unexpectedly
becomes one-sided is the signal that a statement is missing or a parser broke.

**Section invariant:** `Net (excl. Transfers)` must equal Income + Spending +
Investments, and `Rows outside a section` must be 0. A non-zero count means a
category is not in the tree: such rows still reach Net but appear in none of the
four blocks.

**Currency invariant:** the Summary adds `Amount` regardless of `Currency`, so
the `Non-EUR rows` check (base currency = the dominant one in the data) must be
0; a non-zero count means totals are mixing currencies and those rows need
converting. The checks sit at the top of the Summary (rows 4–8; the month header
is row 10) — test scripts that scan for them should search by label, not row.

**Excel is installed (16.0) and drivable via COM from PowerShell.** Formulas,
dropdowns and data validation are inert strings until Excel opens them, so
workbook changes are not verified by ClosedXML round-tripping. Open the report,
`CalculateFullRebuild()`, then assert on computed values; check `SpecialCells(-4123, 16)`
for formula errors. Exercise the real workflows — re-assign a category, insert a
split row, append at the bottom — and assert the **per-month column** (not just
Total) tracks them. This caught three bugs that all looked fine on paper.

Kill stray `EXCEL` processes between runs; a file that fails to open with "Unable
to get the Open property" usually means the workbook is corrupt, not that COM broke
(confirm by opening a fresh workbook).

## Data handling

The repo is meant to be publishable as a public template, so **personal data is
kept out of git**:
- `config/*.json` (real rules with the user's name and their merchants) is
  git-ignored; only the sanitised `config/*.example.json` templates are tracked.
- `input/` (bank CSVs) and `output/` (generated reports) are tracked as empty
  folders via a `.gitkeep` each, so a fresh clone has them; everything else in
  them is git-ignored. Keep the `!/input/.gitkeep` / `!/output/.gitkeep`
  exceptions in `.gitignore`, and never commit anything else from these folders.
- `Examples/` holds the user's real bank exports and is git-ignored — real IBANs
  and transaction history.
- `design/` holds the Windows app's design handover and is git-ignored.

Never commit any of these, and don't paste account numbers, the user's name, or
counterparty names into commit messages, code, or the `*.example.json` templates.
When editing the example templates, keep them to common/placeholder merchants and
the `YOUR NAME` placeholder. Test fixtures are invented from scratch (all-zero
IBANs, `YOUR NAME` / `FRIEND EXAMPLE`, common chains); never copy rows from a real
export into them. Some tests assert on the example templates' ordering, so
reordering those rules can fail a test on purpose.

Categorisation touches the user's money. When a merchant is genuinely ambiguous,
leave it `Uncategorized` (highlighted yellow for manual assignment) rather than
guessing — that is a valid end state, not a gap to close.
