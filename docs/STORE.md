# Publishing to the Microsoft Store

The app is called **Offworld Budget**. The repository, projects and environment variables keep the
name FinanceTracker.

The Windows app ships as an MSIX package. Normal builds stay unpackaged, so `dotnet run`
keeps working; a Store build adds `-p:FinanceTrackerPackage=true`.

## Before the first upload

1. **The name is reserved:** Offworld Budget, Store ID `9MTKJF62TT7P`. A reservation lapses after
   three months without a submission.
2. **The product identity** from Product management › Product identity is in
   `src/FinanceTracker.App/Package.appxmanifest`. The package family name is
   `53119mykolad.OffworldBudget_brc5zbkqaxtwe`.
3. **Price and trial:** a paid app (about €9.99) with an unlimited free trial.
4. **Privacy policy page.** The Store listing needs one.
5. **An address for problem reports** in `Problems.Address`. Without one a report can only be copied. The
   privacy policy says how reports are handled.
6. **Test the AI model in the installed package.** Foundry Local has only been run unpackaged.

## Paid, with a free trial

The Store build is the paid app. Every other build is never limited and has no Store code.

- **What the trial does:** everything, except three things. The rules are in
  `FinanceTracker.Licensing.TrialAllowance`.
  - Excel export works for one month. The first month exported becomes that month and can be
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
