# Accounting and month-end

[Back to the guide](README.md)

Mistakes here change the company's books. Read this page before you touch posting, inventory, period locks, or financial reports, and have Accounting check the result of any change.

## The general ledger

Every entry is a row in `FilprideGeneralLedgerBook`. Balances and financial reports are computed from these rows.

| Column | Meaning |
|--------|---------|
| `Date` | Accounting date. Decides which month the entry belongs to |
| `Reference` | Document number, for example `DR0000000123`. This is the only link back to the document |
| `AccountNo`, `AccountTitle` | Account from the chart of accounts |
| `Debit`, `Credit` | Amounts, up to 4 decimals |
| `ModuleType` | Sales, Purchase, Collection, Disbursement, DebitMemo, CreditMemo, or Journal |
| `SubAccount...` | Who the balance belongs to: customer, supplier, bank account, or company. Used by the subsidiary ledger |
| `Counterparty...` | The other party in the transaction, for reporting |

Two rules for every posting:

1. **Debits must equal credits.** Call `IsJournalEntriesBalanced` before saving. It compares totals rounded to 4 decimals and allows no difference.
2. **Fill in the sub-account** on receivable, payable, and bank lines. Without it, the subsidiary ledger will not agree with the general ledger.

## What each document posts

`EWT` is tax the company withholds from others. `CWT` and `CWV` are tax and VAT that customers withhold from the company. Lines with a zero amount are skipped.

| Event | Debit | Credit | Entry date |
|-------|-------|--------|------------|
| **RR created by lifting date** | Inventory (net of VAT), VAT Input | AP Trade, EWT payable | Lifting date |
| **DR delivered: sale** | AR Trade, AR CWT, AR CWV | Sales, VAT Output | Delivered date |
| **DR delivered: cost** | Cost of goods sold | Inventory | Delivered date |
| **DR delivered: freight** | Freight, VAT Input | AP Hauling, EWT payable | Delivered date |
| **DR delivered: commission** | Commission, and VAT if any | AP Commission, EWT payable | Delivered date |
| **SI posted** | *Nothing is posted* | | |
| **SV posted, period up to this month** | AR Trade, AR CWT, AR CWV | Service income, VAT Output | Service period |
| **SV posted, future period** | AR Trade, AR CWT, AR CWV | Unearned income, VAT Output | Day of posting |
| *Same posting, recognizing the income* | Unearned income | Service income | Service period |
| **CR posted** | Cash in Bank, creditable CWT, creditable CWV | AR Trade, AR CWT, AR CWV | **Day of posting** |
| **CR cleared** | Cash in Bank, tagged to the deposit bank | Cash in Bank, no bank | Clearing date |
| **CR cleared late (cost of money)** | AP Commission, EWT payable | Commission | Deposit date |
| **DM approved** | AR | Sales or service income, VAT Output | Transaction date |
| **CM approved** | Sales or service income, VAT Output | AR | Transaction date |
| **CV and JV posted** | From the voucher's detail lines | From the voucher's detail lines | Voucher date |

Where the code is:

| Entries | Method |
|---------|--------|
| Purchase | `ReceivingReportRepository.PostAsync` |
| Sale, cost, freight, commission | `DeliveryReceiptRepository.PostAsync` |
| Everything else | `PostAsync` in the document's repository |

**Watch the CR date.** The period lock is checked against the CR's transaction date, but the entries are dated the day someone clicks Post. A December receipt posted on January 2 is a January entry. Provisional receipts are also dated the day of posting.

Two exceptions to remember:

- **A check voucher whose supplier name starts with `MNVP` posts nothing to the ledger.** See `ShouldSkipGeneralLedgerEntries` in `CheckVoucherRepository`.
- CV detail lines marked `IsDisplayEntry` are for printing only and are not posted.

### Accounts written in the code

Posting uses fixed account numbers. **Do not renumber or delete these accounts** without changing the code.

| Account | Number |
|---------|--------|
| Cash in Bank | 101010100 |
| AR Trade / CWT / CWV | 101020100 / 101020200 / 101020300 |
| AR Non-Trade | 101020500 |
| Inventory, per product | 101040x00 |
| VAT Input | 101060200 |
| Creditable withholding tax / VAT | 101060400 / 101060600 |
| AP Trade / Commission / Hauling | 201010100 / 201010200 / 201010300 |
| VAT Output | 201030100 |
| EWT payable 1% / 2% / 5% / 10% / 0.5% | 201030210 / 220 / 230 / 240 / 250 |
| Sales / COGS, per product | 40101xx00 / 50101xx00 |
| Freight / Commission, per product | 50201xx00 / 50301xx00 |

The product account is chosen by product code in `Repository<T>`. Codes in use are `PET001` Biodiesel, `PET002` Econogas, `PET003` Envirogas, and `PET006` Diesel. An unknown code stops the posting with an error. See [adding a product](maintenance-guide.md#add-a-product).

## Computing amounts

All money math belongs in two helpers. Do not write VAT or rounding formulas anywhere else.

| Helper | Holds |
|--------|-------|
| [DecimalRoundingHelper](../IBS.Utility/Helpers/DecimalRoundingHelper.cs) | 12% VAT, rounding to 4 decimals (half away from zero), net of VAT, EWT, amount from unit price |
| [WithholdingTaxHelper](../IBS.Utility/Helpers/WithholdingTaxHelper.cs) | Default withholding rates and their account numbers |

The browser shows a preview with `roundToFour` in `site.js`. The server computes the amount that is saved.

## Inventory

Code: [InventoryRepository](../IBS.DataAccess/Repository/Filpride/InventoryRepository.cs)

- Stock is tracked **per product and per purchase order**.
- `AverageCost` is not a weighted average. It is the cost of the latest purchase on that PO.
- Entries are ordered by date, with purchases before sales on the same day. A late or backdated entry recomputes every row after it.
- **Recomputing stock does not change cost entries already in the ledger.** Price updates post the difference separately. For other corrections, use re-journal.

## Unpost, void, and correct

| Method | Ledger effect | Use when |
|--------|---------------|----------|
| Unpost | Deletes the document's entries | The month is still open and the document must be edited |
| Void | Adds opposite entries **dated today** | The transaction should not have happened |
| Price, cost, freight, or commission update | Posts only the difference. Dated like the original, or the **first day of the current month** if the original month is locked | The amount changed after posting |
| Hauler change on a delivered DR | Moves the whole hauling payable from the old hauler to the new one, plus any difference in amount or tax. Same dates as above. Refused when the freight already has a payment | The wrong hauler was recorded |
| Debit or credit memo | Posts a new document | The customer's bill must change |

Because a void is dated today, voiding an old document changes **this** month's totals, not the old month's.

## Locking and closing a month

These are two different things, and both are Admin only.

| | Posted period (lock) | Monthly period (close) |
|---|---|---|
| Purpose | Stop changes to a month | Save the month's balances for financial reports |
| Per | Module and month | Month |
| Code | `PostedPeriodController` | `MonthlyPeriodController`, `MonthlyClosureService` |
| Table | `PostedPeriods` | GL period balances, sub-account balances, monthly NIBIT |

### The lock

A locked module rejects new or changed documents dated in that month. The check is **written in each action**, not applied automatically:

- `GetMinimumPeriodBasedOnThePostedPeriods(module)` gives the earliest date a form accepts.
- `IsPeriodPostedAsync(module, date)` stops an edit, post, or unpost.

If you add an action that changes a document, you must add the check yourself. **These do not check the lock today:** ATL and PO actions, posting an RR, marking a DR as delivered, voiding any document, disbursement dates, and batch re-journal.

Price, cost, commission, freight, DM, and CM changes that affect a locked month are recorded in `LockedPeriodAdjustments`. The Comparative Report and the "Updates" reports in the General Ledger menu read this table.

### The close

`MonthlyClosureService.CloseAsync` does all of this in one database transaction:

```mermaid
flowchart TD
    A[Month is locked] --> B[Earlier months are closed]
    B --> C[Every DR in the month has an RR]
    C --> D[Compute net income and retained earnings]
    D --> E[Save the balance of every account and sub-account]
    E --> F[Create next month's amortization JVs, unposted]
    F --> G[Reverse accrual JVs on the first day of next month]
```

If any check fails, nothing is saved and the message says why.

- Net income: accounts starting with `4` or `601` add, and all other income statement accounts subtract. A new account must follow this numbering.
- Step A passes when **any one** module is locked for the month. Lock every module before closing.

**Reopening** a month marks its saved balances, and those of every later month, as invalid. You must close them again in order. Reopening does **not** remove the amortization JVs or accrual reversals that the first close created, and closing again does not rebuild them. If you changed a source JV while the month was open, check next month's JV and reversal by hand.

### Month-end steps

1. Post all documents for the month.
2. Record the lifting date of every DR, or cancel the DR.
3. Check that the trial balance is balanced and the subsidiary ledger agrees with the general ledger.
4. Lock every module on the Posted Period page.
5. Close the month on the Monthly Period page.
6. Review and post the amortization JVs created for the next month.

## Correction tools for Admin

Both are in the Utility menu and use `TransactionMasterControlService`.

**Entries Master Control** corrects the particulars, payee, or check details of a posted CV, JV, SI, SV, or CR. The period must be open.

**Batch ReJournal** deletes the ledger entries of one month's posted documents and posts them again from the saved documents. For purchases and sales it also rebuilds the stock records. Use it after fixing a posting bug.

> **Before running Batch ReJournal**
>
> - Back up the database. There is no undo.
> - It does not check whether the month is locked or closed. Saved balances of a closed month do not update by themselves. Reopen and close the month again.
> - It deletes entries by document number, **including entries dated in other months**. For example, a price update posted in a later month is deleted, and its amount moves back to the delivery month. JVs are the exception: entries dated in later months are kept, because the close posts accrual reversals there and nothing else can create them again.
> - Compare the trial balance before and after.
