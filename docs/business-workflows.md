# Business workflows

[Back to the guide](README.md)

This page follows each document from creation to completion. Statuses are the exact values saved in the database. For the ledger entries behind each step, see [Accounting and month-end](accounting.md).

**Words used on every document**

| Action | What it does |
|--------|--------------|
| **Post** | Makes the document final and, for most documents, writes the ledger entries |
| **Unpost** | Returns it to an editable state and **deletes** its ledger entries |
| **Cancel** | Stops a document that is not posted yet |
| **Void** | Admin only. Stops a posted document and adds **reversing entries dated today** |

A normal user can cancel or unpost only if their department has that permission.

## From order to delivery

### Customer Order Slip (COS)

Code: `CustomerOrderSlipController`, `CustomerOrderSlipRepository`

```mermaid
stateDiagram-v2
    [*] --> ForApprovalOfMarketing: create
    ForApprovalOfMarketing --> ForApprovalOfCNC: MarketingSupervisor
    ForApprovalOfCNC --> Created: CncManager
    Created --> ForAtlBooking: appoint supplier
    ForAtlBooking --> ForApprovalOfOM: book ATL
    ForApprovalOfOM --> ForApprovalOfFM: OperationManager
    ForApprovalOfFM --> ForDR: FinanceManager
    ForDR --> Completed: balance is zero
```

Other endings are `Disapproved`, `Expired`, and `Closed`.

- At least one attachment is required to create a COS.
- **Appoint supplier** links the COS to one or more purchase orders and splits the quantity between them.
- Changing the product or quantity while the COS is `Created` sends it back to Marketing.
- A COS expires 7 days after it is created. The daily job marks it `Expired`. Two customers are exceptions **written in the code** by name: one gets 14 days, and one never expires. See [special names in the code](maintenance-guide.md#special-names-in-the-code).
- The customer's available credit is the credit limit less this month's deliveries and open COS that are ready for delivery.
- **Change Price** and **Change Commission** work after delivery too. They recompute the related DRs and post adjustment entries.

### Authority To Load (ATL)

Code: `AuthorityToLoadController`

- Booking an ATL reserves quantity from the supplier appointed to each COS and sends those COS to the Operation Manager.
- One ATL can cover several COS and suppliers.
- It is valid until 4 days after the booking date. The validity date can be extended.
- It cannot be edited once a DR uses it, or when one of its COS is closed or completed.

### Delivery Receipt (DR)

Code: `DeliveryReceiptController`, `DeliveryReceiptRepository`

```mermaid
stateDiagram-v2
    [*] --> PendingDelivery: create
    [*] --> ForApprovalOfOM: create with freight that differs from the COS
    ForApprovalOfOM --> PendingDelivery: OperationManager
    PendingDelivery --> ForInvoicing: mark as delivered
    ForInvoicing --> Invoiced: sales invoice posted
    Invoiced --> ForInvoicing: sales invoice unposted or voided
```

This is the most important document in the system. Three separate events happen on it:

| Event | Action in the code | Result |
|-------|--------------------|--------|
| **Create** | `Create` | Deducts the quantity from the COS and ATL. A COS with no balance becomes `Completed` |
| **Lifting date** | `RecordLiftingDate` | Creates **and posts** a Receiving Report for each PO, adds stock, records the payable to the supplier |
| **Delivered** | `Delivered` | Records the sale, cost, freight, and commission in the ledger and takes the product out of stock |

- The delivered date cannot be more than 2 days in the past, except for Admin.
- **The action named `Post` on this controller is the Operation Manager's approval.** It does not write ledger entries. `Delivered` does.
- Voiding a DR also voids its Receiving Reports.

### Receiving Report (RR)

Code: `ReceivingReportController`, `ReceivingReportRepository`

Normally created by `AutoGenerateReceivingReport` when the lifting date is recorded, with status `Posted`. The quantity cannot exceed what is left on the PO.

### Purchase Order (PO)

Code: `PurchaseOrderController`, `PurchaseOrderRepository`

```mermaid
stateDiagram-v2
    [*] --> Pending: create
    Pending --> Posted: post
    Posted --> ForApprovalOfOM: update price
    ForApprovalOfOM --> Posted: OperationManager approves
    Posted --> Closed: close
```

When a new price is approved, `UpdateActualCostOnSalesAndReceiptsAsync` updates the RRs that already used the PO, recomputes the stock cost, and posts entries for the difference.

A **sub-PO** has the number of its main PO plus a letter.

## Billing and collection

### Sales Invoice (SI)

Code: `SalesInvoiceController`

`Pending` → `Posted`. Posting marks the DR as `Invoiced`. **It writes no ledger entries**, because the sale was recorded when the DR was delivered.

### Service Invoice (SV)

Code: `ServiceInvoiceController`, `ServiceInvoiceRepository`

`Pending` → `Posted`. Posting writes the receivable and the income. The service named `TRANSACTION FEE` is special: it has no VAT or withholding, and when it is linked to a DR, posting it reverses that DR's entries.

### Collection Receipt (CR)

Code: `CollectionReceiptController`, `CollectionReceiptRepository`

```mermaid
stateDiagram-v2
    [*] --> Pending: create
    Pending --> Posted: post
    Posted --> Deposited: add deposit info
    Deposited --> Cleared: apply clearing date
    Deposited --> Returned: check returned
    Returned --> Redeposited: redeposit
    Redeposited --> Cleared: apply clearing date
    Redeposited --> Returned: check returned
```

- Four kinds: one SI, several SI, one SV, several SV. Each has its own create and edit action.
- **The invoice balance goes down when the CR is created, not when it is posted.** Canceling gives the amount back.
- Balances change only through `ApplyPayment(amount)` on the invoice. A negative amount undoes a payment. Do not set `AmountPaid` or `Balance` yourself.
- A check dated after the end of this month cannot be posted.
- **Cost of money:** when the deposit is late, clearing the CR reduces the commissionee's commission. The formula is payment × 3% × working days late ÷ 360. Weekends and holidays are not counted, and holidays come from Calendarific.
- Posting, unposting, canceling, and voiding first "claim" the row with one database update (`TryClaimForPostingAsync` and similar), so two clicks cannot process it twice. Use the same pattern for new one-time actions.

### Provisional Receipt (PR)

Code: `ProvisionalReceiptController`, `ProvisionalReceiptRepository`, `ProvisionalReceiptTaggingService`

Uses the same statuses as the CR. The credited account comes from the **Collection Category** master file, which also says whether the receipt must be tagged to an employee, company, or bank account.

### Debit Memo and Credit Memo (DM, CM)

Code: `DebitMemoController`, `CreditMemoController`

`ForApprovalOfFM` → `Posted`. The Finance Manager's approval also posts it. The `Edit` and `Unpost` actions return it to `ForApprovalOfFM`.

## Paying suppliers and other payees

### Trade check voucher

Code: `CheckVoucherTradeController`, `CheckVoucherRepository`

`ForPosting` → `Posted`. There are three kinds:

| Kind | Pays | Based on |
|------|------|----------|
| Supplier | Fuel | RRs |
| Commission | Commissionee | DRs |
| Hauler | Freight | DRs |

The amount is reserved on the RR or DR when the CV is created, so the same delivery cannot be paid twice. Posting marks it as paid.

### Non-trade check voucher

Paid in two steps: first the invoice, then the payment.

```mermaid
stateDiagram-v2
    [*] --> ForApproval: create invoice
    ForApproval --> ForPosting: AccountingManager
    ForPosting --> ForPayment: post invoice
    ForPayment --> Paid: post payment that covers the balance
```

| Screen | Controller | Note |
|--------|------------|------|
| Invoice | `CheckVoucherNonTradeInvoiceController` | Editing after approval sends it back for approval |
| Payroll invoice | `CheckVoucherNonTradePayrollInvoiceController` | Starts at `ForPosting`, with no approval step |
| Payment | `CheckVoucherNonTradePaymentController` | One payment can cover several invoices, and one invoice can have several payments |

**Advances to employees** are created on the payment screen. After posting they are `Unliquidated`, then `Liquidated`.

### Disbursement

Code: `DisbursementController`

Records two dates on a posted CV: DCP first, then DCR. Changing the DCP date clears the DCR date. The same dates are copied to the connected invoices. The period-lock check on these dates is commented out in the code, so dates in a locked month are accepted.

## Journal Voucher (JV)

Code: `JournalVoucherController`, `JournalVoucherRepository`

`ForApproval` → `Pending` → `Posted`

| Type | Use | Approver |
|------|-----|----------|
| Liquidation | Close an employee advance | AccountingManager or ManagementAccountingManager |
| Accrual | Record an expense early. Can reverse itself next month | ManagementAccountingManager |
| Amortization | Spread an amount over months. Month-end close creates the next one | ManagementAccountingManager |
| Reclass | Move an amount between accounts | ManagementAccountingManager |

The status `Pending` means "approved and waiting to be posted" here. On other documents it means "new".

## Who approves what

`Admin` can do every approval.

| Document | Role | HeadApprover too? |
|----------|------|-------------------|
| COS, step 1 | MarketingSupervisor | Yes |
| COS, step 2 | CncManager | Yes |
| COS, step 3 (after ATL booking) | OperationManager | Yes |
| COS, step 4 | FinanceManager | Yes |
| DR with a different freight | OperationManager | Yes |
| PO price change | OperationManager | Yes |
| Debit memo and credit memo | FinanceManager | No |
| Non-trade invoice | AccountingManager | No |
| Journal voucher | See the table above | No |

When you change an approval, also update the Home dashboard queries in `HomeController`, the notification call, and the Help page.

## Document numbers

Each repository has a method that reads the last number and adds one.

| Document | Documented | Undocumented |
|----------|------------|--------------|
| COS | `COS0000000001` | Same series |
| DR | `DR0000000001` | `DRU000000001` |
| RR | `RR0000000001` | `RRU000000001` |
| PO | `PO0000000001` | `POU000000001` |
| SI | `SI0000000001` | `SIU000000001` |
| SV | `SV0000000001` | `SVU000000001` |
| CR | `CR0000000001` | `CRU000000001` |
| PR | `PR0000000001` | `PRU000000001` |
| DM / CM | `DM0000000001` / `CM0000000001` | `DMU000000001` / `CMU000000001` |
| Trade CV | `CV0000000001` | `CVU000000001` |
| Non-trade invoice | `INV000000001` | `INVU00000001` |
| Non-trade payment | `CVN000000001` | `CVNU00000001` |
| JV | `JV0000000001` | `JVU000000001` |
| ATL | `FRI-{year}-{number}` | None |

- Numbers containing `BEG` (`SIBEG`, `POBEG`, `RRBEG`) are beginning balances from the old system. They are skipped when finding the last number.
- Two users saving at the same moment can get the same number. The unique index then rejects the second save, and the user must try again.
- Find the last number by length first, then by value, as every repository does. Sorted as plain text, `FRI-2026-999` comes after `FRI-2026-1000`.
