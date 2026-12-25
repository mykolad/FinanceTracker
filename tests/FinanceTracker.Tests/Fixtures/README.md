# Test fixtures

Made-up statements in the shape of the banks' real exports. Every
name, IBAN, reference and amount here is invented: IBANs are all-zero
placeholders, people are `YOUR NAME` / `FRIEND EXAMPLE`, merchants are common
chains. **Never replace these with, or paste rows from, a real export.**

- `seb-sample.csv` - CRLF line endings, quoted fields, a `;` and doubled quotes
  inside a quoted field, `1 234,56` thousands, a footer row with no date/amount.
- `revolut-sample.csv` - balance summary block, two EUR tables (main + pocket),
  a USD table with bracketed EUR equivalents, and a savings section that must be
  ignored. The `Balance summary` figures are the reconciliation target:
  each account's transactions sum to closing minus opening.

- `revolut-account-sample.csv` - the single-account layout with the same euro
  transactions as `revolut-sample.csv`, pocket included, so importing both must
  add nothing. One has its fee listed apart, and a cancelled hold is extra.

- `wise-*-sample.csv` and `wise-*-camt053-10.xml` - the same payments of two
  Wise balances in both formats, with fees inside the amounts, a top-up, a
  payment to another own account and a conversion between the two balances.

`.gitattributes` marks `*.csv` as `-text`, so the bytes stay as written.
