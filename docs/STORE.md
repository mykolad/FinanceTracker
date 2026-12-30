# Publishing to the Microsoft Store

The app is called **Offworld Budget**. The repository, projects and environment variables keep the
name FinanceTracker.

The Windows app ships as an MSIX package for Windows 11 only. Normal builds stay unpackaged, so `dotnet run`
keeps working; a Store build adds `-p:FinanceTrackerPackage=true`.

## Before the first upload

1. **The name is reserved:** Offworld Budget, Store ID `9MTKJF62TT7P`. A reservation lapses after
   three months without a submission.
2. **The product identity** from Product management › Product identity is in
   `src/FinanceTracker.App/Package.appxmanifest`. The package family name is
   `53119mykolad.OffworldBudget_brc5zbkqaxtwe`.
3. **Price and trial:** a paid app (about €9.99) with an unlimited free trial.
4. **Privacy policy page:** https://mykolad.github.io/FinanceTracker/privacy.html
5. **The text for every field of Partner Center** is in [store-listing.md](store-listing.md), with the pictures next to it.
6. **Try the installed package** on an Intel PC and on an ARM one (below). GitHub's machines have no GPU, so the AI model on one
   has to be tried by hand.

## Paid, with a free trial

The Store build is the paid app. Every other build is never limited and has no Store code.

- **What the trial does:** everything, except three things. The rules are in
  `FinanceTracker.Licensing.TrialAllowance`.
  - Excel export works for one month, or days of it. The first month exported becomes that month and can be
    exported again as often as the user likes. The month is kept with the synced data, so it is
    the same on all of the user's PCs.
  - The export of shared spending, for two people to put together, is only in the full version.
  - History shows the last 12 months, counted from the newest month with data, without the year
    before to compare with. The summary of any single month stays free, however old.
- **How the app knows:** `Services/LicenseSources/StoreLicenseSource.cs` asks the Store. If the
  Store can't be asked at all, the app counts as bought rather than hold back someone who paid.
- **Trying it without the Store:**
  ```powershell
  $env:FINANCETRACKER_SIMULATE_TRIAL = '1'; dotnet run --project src/FinanceTracker.App
  ```
  In the Store build the same variable makes a bought copy act as a trial. It can't unlock anything.

## Build the package

One architecture at a time, `x64` or `ARM64`:

```powershell
dotnet build src/FinanceTracker.App -c Release -p:Platform=x64 -p:FinanceTrackerPackage=true
```

The package lands in `artifacts/store/`. It isn't signed: the Store signs what is uploaded.

## Get both packages from GitHub

The workflow **Store package** (Actions › Store package › Run workflow) builds both and tries each one installed, on an Intel and on
an ARM machine: it opens, keeps its data in its own place, opens again after a crash, closes, and leaves nothing when it is
removed. It has two downloads:

- `for-partner-center`: the two files to upload.
- `for-testing`: the same two, signed with a certificate made for that one run, and `install.ps1`.

To try one, unzip `for-testing` and run this in its folder. Windows asks for an administrator once, to trust the certificate:

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1            # installs the one for this PC
powershell -ExecutionPolicy Bypass -File install.ps1 -Remove    # takes the app, its data and the certificate off again
```

To go on to a newer test version, close the app and install that one over it, without `-Remove`: the data stays.

**On a PC where the app has run from source, rename `%LOCALAPPDATA%\Offworld Budget` first.** Windows gives an installed app a
place of its own for new files (`%LOCALAPPDATA%\Packages\53119mykolad.OffworldBudget_brc5zbkqaxtwe\LocalCache\Local\Offworld Budget`),
but lets it change files that are in the usual one already. The database would then be in one and what belongs to it in the other. The script stops when that
folder is there. With a sync folder the data comes back by itself.

Remove the test version before installing the one from the Store: both have the same identity and another signature.

The workflow makes each package's version from the first two numbers of `Version` in `Package.appxmanifest` and the number of its
run, such as 1.0.7.0, so a later one can always be uploaded, and installed over an earlier one. For a package built by hand, raise the
third number yourself. The fourth has to stay 0.

## Pictures

`tools/demo-data` makes an invented household, and every picture for the Store and the website is taken with it. Never use real data.

```powershell
dotnet run --project tools/demo-data -- C:\tmp\demo
$env:FINANCETRACKER_DATA_FOLDER = 'C:\tmp\demo'
$env:FINANCETRACKER_CAPTURE = 'wait 2000;size 1280x800;month 2026-11;go summary;wait 1500;png C:\tmp\1-summary.png;quit'
dotnet run --project src/FinanceTracker.App
```

The Store wants at least 1366 × 768 pixels, so Windows has to be scaled to 125% or more.
