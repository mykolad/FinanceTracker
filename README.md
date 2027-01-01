# FinanceTracker

Offline replacement for Spiir. Feed it SEB, Revolut, LHV and Wise statements, get an Excel
report with two-level categories (e.g. `Transport` → `Fuel`) that you can edit by
hand afterwards. The CSV export you saved from Spiir works too.

It reads as a cash-flow statement — **Income, Spending, Investments, Transfers** —
with a second `Shared`/`Private` tag on every row, so the family budget falls out
of the same report as your personal view.

Nothing leaves your machine: no bank APIs, no cloud, no telemetry. The only
network access is the one-time NuGet restore when you first build.

## Quick start

```powershell
# 1. Drop your SEB / Revolut / LHV / Wise statements into input/  (any filename, all banks can sit together)

# 2. Run
dotnet run --project src\FinanceTracker

# 3. Open the report - named after the data's month, e.g. finance-2026-06.xlsx
start output\finance-<month>.xlsx
```

The bank is detected from the file contents, so you don't need to name the files
in any particular way.

### The Windows app

**Offworld Budget**: the same import, rules and report behind a Windows 11 app, where you review a month, edit rules
with a live preview and export to Excel without touching JSON:

```powershell
dotnet run --project src\FinanceTracker.App
```

Your `rules.json`, `tags.json` and `categories.json` come in through the ⋯ menu
on the app's Rules page. The app keeps its data on your PC, or in step between your PCs through a folder in your own
OneDrive or any other cloud folder you pick, such as Google Drive or iCloud Drive. See [docs/STORE.md](docs/STORE.md) for the Microsoft Store build.

### The iPad and Mac app

The same app for an iPad and a Mac, in Swift on top of the same C# code, is in `apple/` and not released yet. It needs iPadOS or macOS 26, and a Mac with Xcode and the
.NET SDK to build it:

```bash
apple/build-app.sh osx-arm64 /tmp/offworld
open -n /tmp/offworld/OffworldBudget.app --args --sample --ready    # with invented payments
```

To install it on an iPad, open `apple/OffworldBudget.xcodeproj` and put your own team in `apple/Signing.local.xcconfig`, as `apple/Signing.xcconfig` says.

### Options

These are the console app's.

| Option | Default | Purpose |
| --- | --- | --- |
| `--input <dir>` | `input/` | Folder to scan for `*.csv` and `*.xml` |
| `--output <file>` | `output/finance-<data month>.xlsx` | Report path. The default follows the data's month (e.g. `finance-2026-06.xlsx`), so re-running a month always overwrites that month's file |
| `--config-dir <dir>` | – | Folder holding your personal `rules.json` / `categories.json` / `tags.json` (see below) |
| `--rules <file>` | resolved (see below) | Categorisation rules |
| `--categories <file>` | resolved (see below) | Category tree |
| `--tags <file>` | resolved (see below) | Tags (Shared/Private) and their rules |
| `--dump-csv <file>` | – | Also write a flat CSV of parsed rows (handy for debugging) |

Config paths are resolved per file, first hit wins: an explicit `--rules` (etc.)
→ `<config-dir>/<name>.json` if `--config-dir` or the `FINANCETRACKER_CONFIG`
environment variable is set → `config/<name>.json` (your local copy, git-ignored)
→ `config/<name>.example.json` (the tracked template). So a fresh clone runs on
the examples, and your real config can live anywhere private.

Debugging: open `src/FinanceTracker` in Visual Studio / Rider / VS Code and hit F5.
It is a plain console app, so breakpoints work normally.

## The Excel report

Four sheets:

- **Transactions** – every row except transfers, as an Excel table. Two dropdowns
  and no more: **`Category path`** (`Spending > Groceries > Supermarket`) and
  **`Tag`**. `Section`, `Category` and `Subcategory` are formulas derived from
  the path, shown in grey — read-outs, not things to fill in. Rows still
  uncategorised are highlighted yellow, untagged `Tag` cells orange. The `Rule` /
  `Tag rule` columns explain why a row was filed where it was; they are grouped
  and collapsed — the `+` button above `Notes` unfolds them.
- **Transfers** – the same table, but only moves between your own accounts. They
  get a sheet of their own because the many correctly-matched pocket legs would
  bury the rows that actually need review. One-sided legs are highlighted blue.
  Editing works identically on both sheets, and the Summary always counts both —
  re-categorise a "transfer" into real spending (or the reverse) and it keeps
  counting, whichever sheet the row sits on.
- **Summary** – the checks first (see below), then the four sections and `Net`,
  spending by tag, and the detail (section → category → subcategory × month)
  with a `Total` column and one column per tag. Everything is live `SUMIFS` over
  both transaction sheets, so it updates as you edit. Zeros render as `–` so the
  real numbers stand out, and data bars on the Spending `Total` column rank the
  categories at a glance. The detail is a two-level outline: the `1 2 3` buttons
  top-left collapse it to categories only, or to bare section blocks.
- **Categories** – the category tree, its section mapping, and the tag list that
  feed the dropdowns.

The checks pinned at the top of the Summary are the to-do list and the "can
these numbers be trusted" signal: rows still uncategorised, rows still untagged,
one-sided transfers, rows whose category is outside the tree, and rows in a
foreign currency (their amounts would be summed as-is, so convert them first).

### The four sections

The report is organised as a cash-flow statement:

| Section | Meaning |
| --- | --- |
| **Income** | money coming in |
| **Spending** | money consumed — this is what the family budget is about |
| **Investments** | money moved into (or back out of) pension, securities, savings |
| **Transfers** | moves between your own accounts; neutral |

`Net (excl. Transfers)` = Income + Spending + Investments. Transfers are excluded
because moving your own money between accounts changes nothing.

A section is not a third dropdown: it is derived from the category, so a category
belongs to exactly one section and cannot be orphaned or double-counted.
Re-assign a category and the row moves section on its own.

Investing is not spending, so `Spending by tag` counts only the Spending section —
a pension contribution never lands in the family budget.

### Editing it

All of these work, and the Summary follows automatically:

- **Re-classify a row** – pick one value in `Category path`. That single choice
  sets section, category and subcategory together; they cannot end up
  contradicting each other, and there is nothing else to update.
- **Re-tag a row** – pick `Shared` or `Private` from the `Tag` dropdown.
- **Split a transaction** – right-click the row → Insert, change the original
  amount, and fill in the new row. Because Transactions is a real Excel table,
  `Month` and the three derived columns fill themselves in. Adding rows at the
  bottom works too. This is also how you split one payment across both tags: a
  joint shop that was half yours becomes two rows, one `Shared` and one
  `Private`.

`Amount` is signed: negative = money out, positive = money in.

### Making it stick

The Excel edits are per-report. To make a change permanent, add a rule to
`config/rules.json`, and next month's report is categorised that way from the
start. The console prints the biggest uncategorised merchants after each run,
which is the list worth working through.

## Config: public template vs. your private copy

Your real rules name merchants you actually pay and — for the "is this my own
transfer?" guard — your own name. That is a map of your life, so it is kept out
of git:

- **Tracked, public:** `config/*.example.json` — sanitised templates with common
  merchants and a `YOUR NAME` placeholder. A fresh clone runs on these.
- **Ignored, private:** `config/*.json` — your real config. `.gitignore` excludes
  `config/*.json` but keeps `config/*.example.json`.

To set up your own, either copy the templates locally:

```powershell
copy config\rules.example.json config\rules.json      # then edit
copy config\categories.example.json config\categories.json
copy config\tags.example.json config\tags.json
```

…or keep them in a private folder (OneDrive, a password store, wherever) and
point the tool at it — nothing personal then lives in the repo at all:

```powershell
$env:FINANCETRACKER_CONFIG = "C:\Users\you\OneDrive\FinanceTracker-config"
dotnet run --project src\FinanceTracker
# or per-run:  dotnet run --project src\FinanceTracker -- --config-dir "<that folder>"
```

`input/` (your CSV exports) and `output/` (the generated reports) are kept in the
repo as empty folders; their contents are git-ignored, for the same reason.

## Configuring categories

`config/categories.json` is the tree: section → category → subcategories. Add,
rename or delete freely; sections and categories appear in the report in the
order they appear here.

```json
"Spending": {
  "Transport": [ "Fuel", "Parking", "Car lease" ]
}
```

The four section names are fixed in meaning (`Income`, `Spending`, `Investments`,
`Transfers`) — `Net` and the family budget are defined in terms of them.

`config/rules.json` is an ordered list — **first match wins**, so specific rules
must sit above general ones. A rule matches when all of its conditions hold:

| Field | Meaning |
| --- | --- |
| `any` | matches if ANY of these substrings appear (case-insensitive) |
| `all` | matches only if ALL of them appear |
| `regex` | .NET regex, case-insensitive |
| `bank` | `SEB` or `Revolut` |
| `account` | substring of the account name, e.g. `Subscriptions` |
| `direction` | `out` or `in` |
| `amountMin` / `amountMax` | bounds on the absolute amount |

The matched text is `Description + Counterparty + the bank's own category`.

## Tags: Shared vs Private

Tags are a second axis, independent of the category tree. The category says *what*
the money went on; the tag says *whose* it is. `Shared` is the family budget,
`Private` is yours. Any tag can pair with any category, and every transaction gets
exactly one — so per category, `Shared + Private + Untagged = Total`, with nothing
double-counted.

Where to read the family number: the Summary's **`Spending out - Shared`** row,
which breaks down by month, and the **`Shared` column** for the per-category
split. ("Out" because those rows count money out only; the per-tag columns to
the right of `Total` are net, which is why the two Untagged figures can differ.)

**Only Spending is split.** Income, Investments and Transfers are `Private` by
default — the Shared/Private question is about what the household consumes, not
about who earns or where savings sit. Three rules at the top of `tags.json` settle
those sections in one line each, so everything after them only ever sees Spending.
`Shared` therefore means "family spending" and nothing else.

`config/tags.json` holds the tag list, the default, and an ordered rule list.
Tag rules run *after* categorisation, so they can match on the category that was
just assigned — which is what keeps the file short. In the template every subcategory
is what its category is; the second rule shows how to add an exception of your own:

```json
{ "name": "Groceries are shared", "whenCategory": "Groceries", "tag": "Shared" }
{ "name": "My lunches are personal",
  "whenCategory": "Eating out", "whenSubcategory": "Everyday meal", "tag": "Private" }
```

Conditions: `whenCategory`, `whenSubcategory`, plus everything `rules.json`
supports (`any`, `regex`, `bank`, `direction`, `amountMin`…) — so a single merchant
can be forced `Private` regardless of its category. First match wins here too, so
subcategory rules must sit above their category rule.

**Which spending is shared is a guess and worth reviewing** — only you know. It
currently assumes: home, the home loan or rent, utilities, groceries, kids, transport,
travel and eating out are shared; health & beauty, subscriptions, leisure, hobbies, gifts,
taxes and financial costs such as bank fees are private.

"By default" is literal, not a cage: if money put aside for the kids is family money to
you, add a rule for `Child savings` above the Investments rule. Any single row can also be
re-tagged in Excel.

Anything no rule matches becomes `Untagged` and is highlighted, rather than being
guessed into your family budget. `Shopping`, `Cash / ATM` and
uncategorised rows are deliberately left there. Transfers are exempt —
they never reach a total, so the report ignores them when counting untagged rows
instead of nagging about the many pocket transfers.

Ordering bites in practice: `"Transfer to personal account, for child savings"`
is both an own-account transfer and real saving. The `Kids savings` rule sits
above the generic `Between own accounts` rule so it wins — flip the order and
that saving disappears into `Transfer` and is never counted as saving.

The tool warns on startup if a rule assigns a category that
`categories.json` doesn't define (such rows would be missing from the Summary).

## How the formats are handled

**SEB** — accounts and credit cards. Semicolon-delimited, `dd.MM.yyyy`, comma decimals, and a separate `D/C`
column that carries the sign. One file can hold several accounts. A debit card's payments can be in it
twice, under the card and under its account, and count once.

**Revolut** — not a flat table but a report:
summary blocks, then one transaction table per account/pocket, then fund and
investment sections. Only the current-accounts transaction tables are imported.
Account names keep their currency (`Personal Account (EUR)`) because the same
account exists per currency and the amounts must not be added together.

Revolut's statement of a single account (one table starting `Type,Product,Started
Date`) works too. Having both in `input/` is fine: the same transaction in two
files counts once. Cancelled payments are left out, and fees are part of the
amount, as in the consolidated statement. This file doesn't name your pockets, so
on its own it puts them together under `Pockets (EUR)`.

**Wise** — the statement of a balance, as CSV or as XML (CAMT.053), one file per
currency. Having both in `input/` is fine. A fee is a row of its own, so money you
send to another account of yours matches what arrives there.

Parsing is checked against the bank's own figures — every Revolut account's
transactions sum exactly to its stated closing minus opening balance.

## Transfers, and how the two legs are matched

Money you move between your own accounts is not spending, so it lands in the
`Transfer` category — the whole of the `Transfers` section — and is excluded from
`Net`. It defaults to the `Private` tag, so it never touches the family view.
In the report these rows live on the separate **Transfers** sheet.

Every transfer appears twice — once leaving SEB, once arriving in Revolut (or
between two SEB accounts, or into a Revolut pocket). Both legs are always
imported and never merged, because each account has to keep reconciling against
its own statement. Instead the legs are *paired*: same amount and currency,
opposite signs, different accounts, dated within 5 days of each other. Each pair
gets a shared id in the `Transfer` column (`T007`), so you can see the two halves
of one movement.

The 5-day window is there because the banks book the same transfer on different
days — one bank can credit a transfer a day or two before the other settles it.

Only `Transfer` rows are ever paired. That restriction is doing real work: a
single month can hold two unrelated payments of the same round amount — say a
savings withdrawal and a holiday rental — which would otherwise look like a
perfect match.

**A leg with no counterpart is labelled `unmatched`** (highlighted blue) and
counted on the Summary as `One-sided transfers`. That figure always equals the
`Transfers` section total: matched pairs cancel, so whatever `Transfers` shows is
exactly the one-sided legs.

Usually one-sided is benign — it just means the other account is not in the
export. Common cases are a top-up from an outside card, or a bank's round-up
transfers whose target account isn't imported. But it is also what a missing
statement or a broken parser looks like, which is why it is reported rather than
buried.

The console prints a summary on every run, of the shape:

```
Internal transfers:
  matched      <n> pairs,   <sum> moved (both legs present, nets to 0.00)
  one-sided    <n> legs,    <sum> <- why Transfers does not net to zero
        <sum>  x1   Apple Pay top-up
        <sum>  x6   round-up transfer
```

Treating the savings deposit as an investment rather than a transfer is what
keeps this list short: the savings withdrawals are a real disinvestment flow,
not an unexplained transfer, so they belong in `Investments`.

### Moves within one bank

Transfers between two SEB accounts and between Revolut pockets are matched the
same way. When both accounts are in the export they pair up cleanly: the pocket
legs net to 0.00 with none left over, and each SEB→SEB move (`Mobile payment`,
`Transfer to own account`, `Payment between own accounts`…) has both legs. The
only single-legged ones are round-ups whose target account is not in the export.

One thing to be aware of when adding rules here: **`Mobile payment` is SEB's label
for any phone-initiated payment**, not a promise that the money stayed with you —
paying a friend looks identical. So that rule also requires your own name on the
counterparty. Without it, paying a friend by phone would be booked as a neutral
transfer and disappear from both your spending and the family budget. A payment to
anyone else now falls through to `Uncategorized`, where you can see it.

One limitation: when several identical amounts move between the same accounts in
the same few days, which specific leg pairs with which is arbitrary (nearest date
wins). The totals and the matched/unmatched counts are unaffected — only the
pairing of one `T00x` id to another is.

## Uncategorised is a valid outcome

Anything without a matching rule stays `Uncategorized` and is highlighted yellow,
to be assigned by hand in Excel. That is a normal end state, not an error — it is
better than a wrong guess, and the Summary still counts those rows.

Two kinds of rows land there:

- **No rule matched.** The console lists the biggest ones after each run.
- **A rule sent them there on purpose.** `Credit card repayment (assign manually)`
  is the example: without the card's own statement its spending is not in these
  exports, so filing the repayment as a `Transfer` would make that spending vanish.
  It is left for you to split or categorise by hand.

That rule has to exist rather than just be absent — SEB describes card repayments
as `Krediitkaardi leping …/põhiosa/…`, so with no rule they would fall through to
the `/põhiosa/` rule and be filed as `Home loan & rent / Home loan`. It must stay
above the loan rules.

Put the card's own statement (SEB) into `input/` as well and its payments become the
spending. The repayment is then filed as `Transfer / Between own accounts`, whatever
the rules say, when it is exactly what the card's payments of the month before add up
to. When it isn't, such as with a statement that starts halfway, it stays for you to
file and the console says so.

A handful of rows typically end up uncategorised: the card repayment, the odd
`Private transfer` or own-name payment that needs a human decision, and a few
unrecognised merchants.

## Toward a yearly overview

`output/` is meant to end up holding one canonical, hand-edited workbook per
month (`finance-2026-06.xlsx`, `finance-2026-07.xlsx`, …) — which is why the
default file name follows the data's month rather than the run date. The two
tables inside each workbook, `TxTable` and `TfTable`, are the machine-readable
interface: stable names, stable columns, and they carry your hand edits. A
yearly workbook can combine them straight from the folder (Power Query → From
Folder) without ever depending on the Summary's layout, which shifts when the
category tree changes. Two habits keep this clean: keep one file per month, and
promote recurring hand edits into `config/rules.json` so next month needs fewer
of them.

## Test data

`Examples/` holds real exports and is **git-ignored** — real IBANs and
transaction history should not be committed. To keep fixtures for tests, strip
the personal details first (account numbers, names) and add the sanitised copies
under a tracked folder.

## License

[MIT](LICENSE).
