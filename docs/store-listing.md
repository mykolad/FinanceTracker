# What goes into Partner Center

The text for each field of the submission, in the order Partner Center asks for it. How the packages are made is in
[STORE.md](STORE.md). The pictures are in [store-pictures](store-pictures).

## Pricing and availability

| Field | Choice |
| --- | --- |
| Markets | All, or fewer if you prefer |
| Audience | **Private audience** for the first submission, with a group of the Microsoft accounts that try it. It can go to public later, but never back. |
| Discoverability | As it is |
| Base price | 9.99 EUR, or the nearest step |
| Free trial | **Unlimited**. The app itself limits what the trial does. |
| Organizational licensing | As it is |

People in a private audience pay the price too, unless they stay in the trial.

## Properties

| Field | Choice |
| --- | --- |
| Category | Personal finance |
| Subcategory | Budgeting + taxes |
| Does the app access, collect or transmit personal information? | Yes: it reads bank statements, on the PC only |
| Privacy policy URL | `https://mykolad.github.io/FinanceTracker/privacy.html` |
| Website | `https://mykolad.github.io/FinanceTracker/` |
| Support contact | `offworldbudget@outlook.com` |

Product declarations:

- **This product incorporates generative AI features**: tick it.
- **Windows can include this product's data in automatic backups to OneDrive**: untick it. The app says that the data stays on
  the PC unless the user chooses a sync folder.
- **Customers can install this product to alternate drives or removable storage**: leave it ticked.
- **Makes purchases without the Microsoft Store**, **pen and ink**: leave unticked.
- **Tested to meet accessibility guidelines**: leave unticked, as nobody has tested it with Narrator and high contrast throughout.

System requirements: memory 4 GB as the minimum (what Windows 11 itself needs) and 8 GB as recommended, for the optional AI. That is an
estimate, not measured. Nothing else is required; a GPU only makes the AI faster.

## Age ratings

It is a utility, not a game or a social app. Every question about violence, fear, sexuality, gambling, language, drugs and so on: **No**.

| Question about | Answer |
| --- | --- |
| Users talking to each other, or sharing content with each other | No |
| Sharing the user's location with others | No |
| Personal information shared with third parties | No |
| Buying digital goods inside the app | Yes, if the question includes unlocking the full version from the trial. Otherwise No. |
| Unrestricted internet access, such as a browser | No |
| Generative AI, if it is asked | Yes: a local model picks a category from the user's own list and reads a question about their numbers. The app shows none of the text it writes. |

## Packages

Upload both files from `for-partner-center`: `OffworldBudget-x64.msix` and `OffworldBudget-ARM64.msix`. Tick
**Windows 10/11 Desktop** only.

## Store listing (English, United States)

**Product name:** Offworld Budget

**Description**

```text
Turn the statements you download from your bank into a clear monthly budget, on your own PC. No account, no bank login, no cloud service.

Optional AI: suggestions come from a generative AI model that runs on your computer. It is a separate download of 2 to 7 GB, only if you choose it. Everything else works without it.

IMPORT WHAT YOU HAVE
Download a statement from your bank and drop it in. Statements from SEB, Revolut, LHV and Wise are read directly, as is the standard XML (CAMT.053) that many European banks offer, and an export you saved from Spiir. For another bank's CSV file, show the app once which column is which.

SORTED FOR YOU
Rules and your own past choices file most payments by themselves. What is left waits for you with a suggestion to keep or change. Moving money between your own accounts never counts as spending.

SEE WHERE THE MONEY WENT
• Income, spending and investing for each month or year, compared with the ones before
• Spending by category as a table, a calendar or a flow
• Regular payments and subscriptions, with price changes
• Events, such as a trip, with everything they cost
• Search, and questions in plain words such as "How much did we spend on groceries in May?"

SHARED AND PRIVATE
Mark what you share with your partner, set your share of the costs and see who owes whom, while each of you keeps your own bank.

PRIVATE BY DESIGN
• Your data stays on your PC, or in a cloud folder of your own if you want it on several PCs
• Encrypt it with a passphrase and unlock the app with Windows Hello
• No ads and no tracking
• The app never asks for your bank login, card number or PIN, and moves no money

FREE TRIAL, WITHOUT A TIME LIMIT
The trial does almost everything: import, sort, and see the summary of every month. These need the full version, which you buy once:
• Exporting more than one month to Excel. The first month you export stays free.
• The Excel export of shared spending
• History further back than the last 12 months
Older payments stay in the app during the trial, and each month's summary keeps showing them.

AI suggestions can be wrong, so you confirm them. To report a bad one, choose Report a problem in Settings, under App and help.

Offworld Budget is made by an independent developer. It is not affiliated with any of the banks or services named here.
```

**Short description**

```text
A clear monthly budget from the bank statements you download, on your own PC. No account, no bank login, no cloud service. Optional AI suggestions run on your computer. Free trial without a time limit.
```

**Product features** (one a line)

```text
Reads statements from SEB, Revolut, LHV and Wise, the standard XML of many European banks, and CSV files you describe once
Files payments by your rules and past choices
Optional generative AI suggestions that run on your own PC
Month and year summaries, with spending by category
Shared and private costs, your share, and who owes whom
Regular payments and subscriptions, with price changes
Events that keep a trip's payments together
Export to Excel
Encryption, with Windows Hello
Sync between your PCs through a cloud folder of your own
```

**Screenshots**, in this order, with their captions:

| File | Caption |
| --- | --- |
| `1-summary.png` | A month at a glance: income, spending, investing and what stood out. |
| `2-spending.png` | Spending by category, shared and private. |
| `3-transactions.png` | What no rule covers yet waits here, with suggestions to keep or change. |
| `4-shared.png` | Shared costs with your partner, and who owes whom. |
| `5-history.png` | A year of months, with trips told apart. |
| `6-regular.png` | Regular payments, and which became more expensive. |
| `7-import.png` | Drop in the statements you downloaded from your bank. |

**Search terms**

```text
budget
bank statement
expense tracker
family budget
shared costs
offline
personal finance
```

**Copyright:** leave empty, or `© 2026 mykolad`. **Developed by:** `mykolad`. **What's new:** empty for the first version.

## Submission options

**Why does the app need `runFullTrust`?**

```text
Offworld Budget is a WinUI 3 desktop app packaged as MSIX, and a desktop app runs with full trust. It uses this to read the bank statement files the user picks or drops in, to write exports where the user chooses, to keep the user's data in step through a folder the user chooses (such as their own OneDrive folder), and to run the optional AI model on the PC in a separate process of the same app. It installs no drivers or services, needs no administrator rights and changes no system settings.
```

**Notes for certification**

```text
WHAT THE APP DOES
Offworld Budget reads bank statement files (CSV or XML) that the user has already downloaded, and shows them as a monthly budget on the PC. It doesn't connect to any bank. It never asks for a bank login, card number, PIN, tax ID or any other credential, and it can't make payments. There is no account and no server of ours.

HOW TO TRY IT
No sign-in is needed. Go through the short setup ("Not now" skips the AI download). To import something without a bank statement, save the lines between the dashes as sample.csv in UTF-8 and drop the file on the Import page. All of it is invented.
--------
"Account";"Document No.";"Date";"Beneficiary's account";"Beneficiary's name";"Beneficiary's bank code";"Type";"(D/C)";"Amount";"Reference number";"Archive ID";"Description";"Fee";"Currency";"Personal code or register code"
"EE000000000000000001";"1";"05.11.2026";"";"Example Employer";"";"MK";"C";"2500,00";"";"A1";"Salary";"0,00";"EUR";""
"EE000000000000000001";"2";"06.11.2026";"";"CORNER CAFE";"";"MK";"D";"12,50";"";"A2";"CORNER CAFE card payment";"0,00";"EUR";""
"EE000000000000000001";"3";"07.11.2026";"";"GREEN BASKET";"";"MK";"D";"45,20";"";"A3";"GREEN BASKET card payment";"0,00";"EUR";""
--------
Transactions, Summary and the other pages then have data.

GENERATIVE AI
Optional, and off until the user downloads a model (2 to 7 GB) in the setup or in Settings. The model runs on the PC through Microsoft Foundry Local. It is used for two things: to pick one category from the user's own list for a payment, and to read a question about the user's own numbers. The app shows only the category or the figures that it works out itself, never text written by the model. Users can report a bad suggestion with Settings > App and help > Report a problem, which opens an email to offworldbudget@outlook.com.

TRIAL
The trial has no time limit. The full version adds Excel export of more than one month, the export of shared spending, and history older than 12 months.

runFullTrust
See the explanation given for the restricted capability.
```
