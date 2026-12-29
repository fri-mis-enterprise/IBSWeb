# Changelog
All notable changes to this project will be documented in this file.

The format of this file follows **Keep a Changelog**  
and this project adheres to **Semantic Versioning (SemVer)**.

---

## [Unreleased]

### Added
- Add an Audit Trail page for Admin users under Utility, showing who did what and when, with filters by date and document type and a search by user, document number, or activity.
- Notify the assigned approver when a Filpride customer order slip, delivery receipt, debit or credit memo, non-trade invoice, or journal voucher starts waiting for approval.
- Add a printable Statement of Account for a Filpride customer, listing unpaid sales and service invoices as of a chosen date with payments, adjustments, balances, days overdue, and totals by age.
- Add a searchable Help page, opened from the main menu, Home, and the Access denied page, that shows users where each task is done, when it is available, who approves it, and why an option can be missing.
- Add a Clearing Date column to the Filpride General Ledger by Transaction and by Account Number Excel exports, showing the cleared date of collection and provisional receipts and the DCR date of check vouchers. (MIS-253)
- Add hauler invoice number, date, and amount to Filpride delivery receipts, with an Edit Hauler Details page for receipts that are for invoicing or invoiced and a dashboard card counting receipts with missing hauler details.
- Add a hauler document type (Documented or Undocumented) to Filpride delivery receipts, required when the delivery option is for pick up by hauler, including when changing the hauler or freight.
- Show the service invoice total when creating or editing Filpride debit and credit memos.
- Block a second submission of a form while the first is still loading, to prevent duplicate transactions.
- Add automated tests for rounding, trade voucher, payee payment, and subsidiary ledger calculations, and a GitHub workflow that runs them on pushes and pull requests to `dev-branch` and `master`.

### Changed
- Block editing a Filpride authority to load when one of its customer order slips is closed or completed, so a finished order is no longer sent back for approval.
- End each account in the Filpride Subsidiary Ledger Excel export with a reconciliation to the General Ledger: total of sub-accounts, entries without a sub-account as one line, and balance per GL. Accounts that have never used sub-accounts are left out when all accounts are generated. (MIS-254)
- Require POST requests with antiforgery tokens for most actions that change records, such as post, unpost, approve, close, print tracking, deposit, clearing, changing the price, commission, or hauler and freight, and rejournaling payments, journal vouchers, and service invoices. Direct links to these actions no longer work.
- Record new and edited Filpride purchase orders, delivery receipts, and service invoices marked Undocumented as VAT-exempt without withholding tax, and hauler charges marked Undocumented as VAT-exempt and tax-exempt.
- Apply the customer's VAT and withholding tax to documented Filpride TRANSACTION FEE service invoices, which were always exempt before.
- Use the VAT and withholding tax details saved on each Filpride sales invoice, delivery receipt, and purchase order in debit and credit memos, printouts, and payable and receivable reports.
- Restrict locking and unlocking of accounting periods to Admin users.
- Restrict the user registration page to Admin users.
- Group the fields of the Filpride customer, supplier, customer order slip, delivery receipt, sales invoice, collection receipt, provisional receipt, debit memo, credit memo, and check voucher forms into labeled sections.
- Replace browser alert and confirmation popups with in-app dialogs, and explain why a list failed to load, such as an expired session, no connection, or no access.
- Open the numeric keypad for amount, quantity, and TIN fields on touch devices and turn off browser autofill for them.
- Improve accessibility with linked form labels, stronger color contrast, and keyboard navigation in the main menu.
- Allow printing of Filpride documents only through the page's Print button, replacing the previous blocking of developer tools, right-click, and keyboard shortcuts.
- Serve SweetAlert2, Select2, DataTables, and Bootstrap Icons from the application instead of external CDNs.
- Total ledger entries in the database during month-end close instead of loading them into the application.

### Fixed
- Include partly paid invoices and service invoices in the Filpride Aging report, age only the unpaid balance, and compute balances as of the chosen date. The unused date range is replaced by As of Date and an optional Invoices Dated From, which starts at the date of the beginning balance invoices so older invoices are not counted twice.
- Compute the Filpride Subsidiary Ledger beginning balances from the ledger and list sub-accounts that carry a balance without movement, so the running balance total agrees with the General Ledger. (MIS-254)
- Compute the Filpride General Ledger by Account Number beginning balances from the ledger, and include entries posted earlier in the month in the beginning balance of both ledgers when Date From is not the first day of the month. (MIS-254)
- Reject conflicting simultaneous payment updates to sales and service invoices, receiving reports, delivery receipts, and check vouchers instead of overwriting the paid amounts.
- Prevent simultaneous requests from posting, unposting, voiding, or canceling the same Filpride collection receipt more than once.
- Apply multiple-invoice collection receipt payments to invoices that are already paid, so voiding the receipt no longer subtracts an amount that was never added, and determine invoice payment status with one rule for all collections.
- Show a message when posting a Filpride collection receipt into a closed period.
- Offer Return Check for deposited service collection receipts, ask for the bank when redepositing them, and stop offering Apply Clearing Date after they are cleared.
- Prevent non-trade check voucher payments from selecting fully paid invoices or exceeding the balance owed to the payee.
- Apply and reverse non-trade check voucher payments across all of a payee's lines on an invoice, and keep other payments intact when a payment is edited, canceled, or voided.
- List only purchase orders of the selected supplier with an unpaid receiving report balance in the Filpride trade check voucher forms, while keeping those already on the voucher being edited.
- Take read-only values, such as addresses, TINs, quantities, prices, terms, and account names, from the saved records instead of the submitted form in Filpride customer order slips, sales invoices, and check vouchers, and reject sales invoices whose delivery receipt does not match the customer order slip, customer, and product.
- Skip zero-amount VAT entries for delivery receipts, and skip adjustment entries when a cost or commission update does not change the amount, or when a freight update changes neither the amount nor the hauler's VAT and withholding tax.
- Post the VAT, withholding tax, and hauler payable adjustments when changing the hauler of a delivered Filpride delivery receipt also changes the VAT or withholding tax, even if the freight amount stays the same.
- Move the whole hauling payable to the new hauler when the hauler of a delivered Filpride delivery receipt is changed, instead of leaving it with the old hauler, and refuse the change when the freight already has a payment.
- Copy the VAT type and withholding tax of new and edited Filpride sales invoices from their delivery receipt, so an invoice for an undocumented receipt created before this version matches the tax posted for that receipt.
- Reject Filpride sales invoices whose document type differs from that of the delivery receipt, and list only delivery receipts of the matching type when creating or editing a sales invoice.
- Compute the VAT subtotal per customer in the Filpride AR Per Customer Excel export from the VAT of its invoices, and show the withholding tax rate in the Aging report instead of 1 or 0.
- Require December of the previous year to be closed before January can be closed.
- Exclude voided and canceled delivery receipts from the month-start unlifted notification, and send it only to active users.
- Stop with an error when the holiday service is unavailable, so the cost of money is not overcharged.
- Sign out users as soon as an administrator deactivates their account, and prevent administrators from deactivating their own account when editing it.
- Allow users to archive only their own notifications.
- Continue Filpride authority to load numbers after 999. The next number repeated 1000 and could not be saved.
- Keep the automatic reversal of Filpride accrual journal vouchers in the next month when their month is rejournaled.
- Send a Filpride customer order slip with the status Created back to Marketing for approval when its product or quantity is changed.
- Keep the expiration date of a Filpride customer order slip when its product or quantity is changed or its supplier is reappointed, so it still expires and counts against the customer's available credit.

### Removed
- Remove the Grand Total row from the Filpride non-trade invoice, non-trade payment, and payroll invoice check voucher lists.
- Remove the Filpride subsidiary ledger trade fuel, commissionee, and hauler/freight report pages with their Excel exports, and the old Trial Balance page, which had no menu links.
- Remove unused PDF and text generation from the Filpride payable, receivable, financial, general ledger, and inventory reports. Their Excel exports are retained.
- Remove unused collection receipt CSV import, batch posting, batch deposit, batch clearing, and series number generation actions.
- Remove the unused delivery receipt creation lock and its notification response, the unused cache service, and the CsvHelper package.

### Deployment
- Apply the `AddedNewColumnsForHaulerDetailsInDeliveryReceiptTable`, `AddXminConcurrencyTokenToInvoices`, `AddXminConcurrencyTokenToPayables`, `AddHaulerDocumentTypeToDeliveryReceipts`, and `AddCustomerTaxDetailsToSalesInvoicesAndDeliveryReceipts` database migrations before using this version.

---

## [v5.7.5] - 2026-12-29

### Changed
- Show the affected quantity and adjustment amounts in the Filpride Comparative Report with four decimals instead of two.
- Show one total per category (Sales, Purchases, Commission, and Freight) in the Filpride Comparative Report for all categories, instead of a single total that mixed them.
- Remove the Value Diff total from the Filpride Comparative Report, which added unit price differences to invoice balance differences.
- Select All instead of Sales as the default category in the Filpride Comparative Report.

### Fixed
- Widen the number columns in the Filpride Comparative Report so that amounts in the millions stay on one line.
- Deduct withholding tax and withholding VAT from the Total Amount Due in the Filpride Sales Invoice, Service Invoice, Debit Memo, and Credit Memo printouts.
- Show withholding tax and withholding VAT as positive amounts in the Filpride Credit Memo printout.

---

## [v5.7.4] - 2026-12-14

### Fixed
- Fix column sorting in the Filpride Collection Receipt list for the Customer and Payment Amount columns.
- Fix sorting by the Status column in the Filpride Journal Voucher export list.
- Fix sorting by the Date, Payee, and Status columns in the Filpride CV Non-Trade Payroll Invoice list.
- Fix sorting by the Created By column in the Filpride Sales Invoice list.
- Disable sorting on the invoice number column in the Filpride Debit Memo list, which failed when clicked.

---

## [v5.7.3] - 2026-12-10

### Changed
- Update the ASP.NET Core, Entity Framework Core, and related Microsoft packages from 10.0.13 to 10.0.16 to resolve known security vulnerabilities (GHSA-47j5-f64q-w7xc and GHSA-rqwp-67g9-2w53) that were failing the build.

---

## [v5.7.2] - 2026-12-09

### Added
- Add a DCP Date column before the DCR Date column in the Filpride CV Disbursement Report Excel export.

---

## [v5.7.1] - 2026-12-09

### Added
- Add supplier address, supplier TIN, category, and supplier ID columns from the linked check voucher to the Filpride Journal Voucher Excel export.

### Changed
- Remove the net assets less total liabilities and equity check against NIBIT from the Filpride Level Account Excel export.

### Fixed
- Calculate freight in the Filpride Liquidation Report Excel export (TOPSHEET and ANNEX A-3) as the quantity received times the delivery receipt's freight rate, instead of the delivery receipt's freight amount and quantity.
- Determine vatable and VAT amounts in the Filpride Sales Invoice Excel export from the customer order slip's VAT type when the invoice has one, falling back to the customer's VAT type.

---

## [v5.7.0] - 2026-12-03

### Changed
- Redesign the Filpride Level One Excel export as the Level Account report. It shows year-to-date balances for every account level with rolled-up totals, one sheet for all levels plus one sheet per level, separate Balance Sheet and Profit and Loss sections, and a check of net assets against NIBIT.
- Require journal entries to balance exactly at the stored four decimals before they post, instead of after rounding the totals to two decimals.
- Show monthly and year-to-date NIBIT in the Filpride Profit and Loss Excel export only after the selected month is closed.

### Fixed
- Subtract contra accounts (normal balance opposite their parent's) from parent totals in the Filpride Profit and Loss and Balance Sheet reports, and count level-five balances correctly in Profit and Loss subtotals.
- Compute VAT as the gross amount less the net-of-VAT amount in delivery receipts, receiving reports, service invoices, credit and debit memos, and non-trade check voucher invoices, so sales or purchases plus VAT always equal the gross amount.
- Rebalance non-trade check voucher payment entries after rounding to four decimals so the debits equal the Cash in Bank credit, and reject payments whose debits and credits differ.
- Subtract the Prior Period Adjustment from retained earnings at month-end close.

---

## [v5.6.1] - 2026-11-24

### Changed
- Aggregate month-end account balances in the database for the Filpride Balance Sheet Excel export, reducing the ledger data loaded by the application.

### Fixed
- Calculate beginning balances in the Filpride Trial Balance Excel export from posted ledger entries before the selected month. Include accounts with prior activity even when they have no entries that month, and apply debit and credit signs consistently in section totals.

---

## [v5.6.0] - 2026-11-23

### Added
- Allow Filpride users to export the Profit and Loss, Balance Sheet, and Statement of Retained Earnings reports to Excel before month-end close. The exports flag unavailable net income or retained earnings figures and indicate when year-to-date net income includes only closed months.

### Changed
- Generate the Filpride Trial Balance Excel export for a selected month using posted ledger activity. When a saved beginning balance is unavailable, the export leaves it blank and calculates the ending balance from that month's activity.

---

## [v5.5.0] - 2026-11-23

### Added
- Allow users to leave the account selection blank in the Filpride Subsidiary Ledger report to export all accounts with qualifying sub-account transactions for the selected date range. The Excel export includes per-account subtotals and a grand total.

---

## [v5.4.0] - 2026-11-10

### Added
- Extend Filpride Excel exports for IBS-RCD with transaction status, linked document IDs, customer and supplier details, withholding information, payment tracking, approval details, and sub-account fields across purchase orders, receiving reports, invoices, receipts, memos, and vouchers.

### Fixed
- Default supplier withholding percentages by category: 0.5% for Trade, 10% for Commissionee, and 2% for Hauler. Automatically derive the withholding tax title from the selected percentage, validate its matching account on save, and clear withholding fields for exempt suppliers.
- Default customer CWT to 0.5% and CWVAT to 5% when withholding is enabled without a selected percentage, while preserving saved percentages when opening the form.

---

## [v5.3.1] - 2026-10-30

### Fixed
- Prevent Transaction Master Control edits to check vouchers, journal vouchers, sales invoices, service invoices, and collection receipts in locked accounting periods. Also block linked payment voucher updates when their periods are locked, and display a message to reopen the affected period.

---

## [v5.3.0] - 2026-10-30

### Added
- Display check amounts in the Filpride disbursement list.
- Add confirmation actions to remove DCP or DCR dates from disbursement vouchers and connected invoices. Removing DCP also clears DCR; removing DCR preserves DCP. Record date removals in the audit trail.

### Fixed
- Align disbursement date filters with the new Check Amount column.
- Validate disbursement date requests and require antiforgery tokens for DCP/DCR updates and removals.

---

## [v5.2.1] - 2026-10-27

### Changed
- Display original and final purchase-order prices separately in PDF and Excel reports, with four-decimal price formatting in Excel.

### Fixed
- Use the approved final purchase-order price consistently for receiving reports, customer order slip product costs, and delivery receipt margin calculations.
- Apply approved price updates to all posted receiving reports for the purchase order, including direct-delivery freight, instead of limiting updates by triggered volume.
- Reject nonpositive or unchanged purchase-order price updates and additional updates while approval is pending; allow cost-adjustment entries for receiving reports without a delivery receipt.
- Replaced Times New Roman with Lato in Filpride PDF reports to address font compatibility after the QuestPDF update.

---

## [v5.2.0] - 2026-10-23

### Added
- Added net-of-VAT, VAT, withholding tax, and customer/supplier information to sales invoice and receiving report Excel exports for IBS-RCD.
- Included referenced check voucher invoice headers and details in journal voucher Excel exports.

### Changed
- Removed worksheet and workbook password protection from Filpride master-file and transaction Excel exports.

### Fixed
- Corrected liquidation report freight cost per liter to use delivery receipt quantities for receipts with freight, including per-hauler and combined cost summaries.

---

## [v5.1.0] - 2026-10-20

### Added
- Stored CWT and CWVAT amounts on debit and credit memos, calculated during create/edit and reused for printing, posting, and re-journal processing.
- Added check amount display and search to trade and non-trade payment check voucher lists, with a check amount footer total on the non-trade payment list.

### Changed
- Standardized sales invoice, service invoice, debit memo, and credit memo printouts with bordered tables and explicit sales, discount, VAT, withholding tax, withholding VAT, and amount-due rows.
- Updated sales and service invoice printouts to display stored withholding totals and deduct discounts from the total amount due.

### Fixed
- Aligned service-invoice debit and credit memo re-journal entries with normal posting so the original invoice discount is not deducted again.

### Deployment
- Apply the `AddDebitMemoWithholdingAmounts` and `AddCreditMemoWithholdingAmounts` database migrations before using the updated memo workflows.

---

## [v5.0.0] - 2026-10-15

### Changed
- **Breaking:** Replaced `POST /jobs/daily-service` and `POST /jobs/start-of-the-month-service` with `POST /api/daily-service` and `POST /api/start-of-the-month-service`. External scheduler targets must use the new URLs.
- Moved daily and start-of-month endpoint definitions into separate API files, with independent registration in `Program.cs` and processing retained in their existing services.
- Removed the Quartz job interfaces, execution attributes, and package dependency from the externally triggered processing services.
- Moved journal voucher amortization and automatic reversals into Admin-only monthly closure. Closing a month prepares entries for the first day of the following month; the anonymous start-of-month endpoint now only creates reminders.
- Updated NuGet dependencies, including ASP.NET Core and Entity Framework Core, PostgreSQL integration, Google Drive, spreadsheet and PDF generation, and logging configuration packages.

---

## [v4.1.2] - 2026-10-15

### Fixed
- Prevented non-trade check voucher payment edits from selecting invoices with a different document type from the saved payment. The validation message directs users to cancel the payment and create a new one when a different document type is needed.

---

## [v4.1.1] - 2026-10-08

### Fixed
- Updated index and export tables across administration, master-file, and transaction pages to use full-width styling and horizontal scrolling, with automatic column-width calculation disabled to reduce layout shifts during searches.

---

## [v4.1.0] - 2026-10-08

### 2026-10-08
- Fixed automatic journal voucher reversals to process only posted vouchers marked for reversal and date the reversal entries to the first day of the month following the voucher transaction date.

### 2026-10-07
- Added document type and documenting company name to trade and non-trade check voucher lists, including invoice, payment, and payroll invoice pages.
- Improved table layouts across administration, master-file, and transaction pages by allowing cell text to wrap while keeping column headings on one line, and hiding duplicate totals footers in scrollable tables.
- Updated the trade check voucher list to display the retained supplier name.

### 2026-10-05
- Added MMSI to the company portal links.

---

## [v4.0.1] - 2026-10-05

### Fixed
- Corrected gross margin report purchase costs and net purchases to use delivery receipt purchase-order details and their VAT treatment.

---

## [v4.0.0] - 2026-10-03

Changes are grouped by the date they reached `master`.

### 2026-10-03
- Fixed transient failures when posting collection receipts and non-trade check vouchers by using focused invoice balance updates.
- Updated data tables across administration, master-file, and transaction pages to support horizontal scrolling and action-menu popovers on smaller screens.
- Updated local file storage so uploads use the application `wwwroot/files` directory without initializing Google Cloud credentials, while preserving cloud storage behavior outside local development.

### 2026-10-02
- Optimized batch re-journal processing with set-based cleanup operations, supporting indexes, and reduced repeated database work across supported transaction types.
- Fixed multiple-invoice collection receipt balance loading and updates to reduce transient database failures.
- Updated re-journal calculations to include delivery receipts in debit and credit memo processing and revised the cost-of-money calculation.

### 2026-09-30
- Added an administration page for activating and deactivating maintenance mode.

### 2026-09-26
- Added multiple-service-invoice collection receipt create, edit, print, posting, and reporting support.
- Redesigned notification retrieval and display to reduce repeated queries and improve notification handling.
- Added net-of-FAO summaries to the accounts payable gross margin report.
- Kept journal voucher amortization particulars editable while removing automatic particulars generation during creation.

### 2026-09-25
- Added remaining EWT and CWV balances to sales and service invoices so collection receipts can apply withholding certificates incrementally.
- Added collection receipt certificate reference fields and aligned service-invoice payment handling with sales-invoice collection flows.
- Updated collection receipt calculations and outputs to use four-decimal precision consistently.
- Added sub-account type information to general ledger and subsidiary ledger reports.
- Fixed multiple-invoice collection receipt layouts and edit validation.

### 2026-09-19
- Added separate FAO supplier reporting to the gross margin report.
- Updated check voucher posting to exclude the MNVP supplier from the affected posting flow.
- Updated journal voucher amortization account selection and validation across create and edit flows.
- Updated trade check voucher models so supplier, commission, and hauler payments use the revised check-number validation.
- Added company selection when resolving AR rediscounting sub-accounts.

### 2026-09-18
- Added counterparty names to general ledger entries and exposed them in general ledger reporting.
- Added check voucher documentation fields that retain whether an undocumented type was documented under another company name.
- Fixed accrued-account selection in journal voucher accrual create and edit flows.
- Fixed sales-entry generation and notification polling behavior.

### 2026-09-17
- Updated receiving report and sales invoice lists to use retained customer, supplier, and product names when related master records are unavailable or have changed.
- Simplified the gross margin report breakdown while preserving its calculated totals.

### 2026-09-16
- Added month-to-date and year-to-date profit-and-loss calculations.
- Added customer BIR document uploads and aligned customer and supplier document storage behavior.
- Fixed delivery receipt general ledger updates to match both the sub-account identifier and sub-account type.

### 2026-09-14
- Updated service invoice posting to recognize unearned income and reject attempts to post an already posted invoice.
- Fixed check voucher invoice editing to reindex journal entries correctly.
- Fixed the account title stored for trade check voucher advances.
- Removed employee-specific tagging from the non-trade check voucher invoice flow in favor of supplier-backed employee records.
- Updated profit-and-loss exports to hide zero-value figures.

### 2026-09-12
- Removed company claims and the remaining unused placement, freight, offsetting, and company-scoped structures from the single-company application flow.
- Completed provisional receipt posting with selectable credit accounts and the required general ledger posting behavior.
- Added antiforgery validation to the affected state-changing action.

### 2026-09-11
- Added a downloadable chart-of-accounts list.
- Added validation that prevents posting future-dated checks.
- Fixed payroll invoice sub-account type persistence.
- Hardened debit memo and credit memo processing against invalid or incomplete state.

### 2026-09-09
- Separated journal voucher material-advance approvals from the other dashboard approval queues.

### 2026-09-08
- Added the revised provisional receipt create, edit, post, print, and credit-account selection workflow.
- Fixed delivery receipt details so approved purchase order price changes are reflected correctly.
- Fixed trade check voucher calculations.
- Updated session-cookie behavior and unposting audit data to retain the username.

### 2026-09-05
- Updated collection receipt editing to restore invoice balances before applying revised allocations and to use the appropriate journal-entry date.
- Fixed purchase journal VAT calculations.
- Added a dedicated service for storing user claims consistently.
- Improved responsive navbar grouping, department resolution, mobile drawer behavior, and print styling.

### 2026-09-04
- Added required columns to the AAS export.
- Updated check-number duplicate validation to include the bank account.
- Updated maintenance mode so active non-admin users are signed out after activation.
- Redesigned the main navigation with accessible mega menus and responsive user and department display.

### 2026-09-03
- Centralized company branding details for report headings, layouts, and login pages.
- Redesigned login behavior and presentation, including remember-me session duration and username display.
- Updated posted-period handling to use the refactored single-company flow.

### 2026-09-02
- Added user-selectable date filtering to the posted collection report.
- Added state guards to prevent repeated or invalid transaction actions.
- Added bank-account activation and deactivation controls.

### 2026-09-01
- Fixed the GASSO FUEL TRADING 14-day expiration rule so it is not overwritten by the standard 7-day rule.
- Added a two-month selection option to journal voucher amortization.
- Fixed notification handling when a request returns an unauthorized response.
- Corrected the configured company portal link.

### 2026-08-28
- Removed company references, company master-file flags, and company-scoped filters from the single-company data model and application workflows.
- Fixed journal voucher accrual submission and transaction-form submission through the logout form.

### 2026-08-27
- Enhanced subsidiary ledger opening and running balance handling and its Excel output.
- Updated purchase order price changes to avoid writing adjustments when the entered price is unchanged.
- Fixed journal voucher accrual recalculation and allowed amortization debit amounts to be edited.
- Added withholding-rate guidance to the sales invoice printout.

### 2026-08-25
- Added account password management and fixed login and maintenance-mode redirect behavior.
- Fixed multiple-invoice collection receipt validation to compare rounded centavos and reject malformed allocations.
- Fixed subsidiary ledger report filtering, opening balances, running balances, and Excel generation.

### 2026-08-24
- Redesigned the inventory report.
- Updated AP monitoring so closed purchase orders report zero unlifted quantities for the prior and current month.
- Fixed receiving report cost updates and allowed administrators to bypass maintenance middleware.

### 2026-08-22
- Added default next-month auto-reversal for journal voucher accrual entries.
- Added journal voucher accrual line removal and editable debit amounts in create and edit flows.
- Removed EWT entries from non-trade supplier advances and updated monthly closure for the revised journal voucher behavior.

### 2026-08-21
- Moved stored CWT and CWV rates from customer order slips to delivery receipts and updated the related invoice, collection, memo, report, and re-journal flows.
- Updated journal voucher amortization to show all eligible OPEX accounts.
- Updated customer order slip actions for records awaiting marketing approval.
- Revised inventory and commission calculations and retained the posting username during re-journal processing.

### 2026-08-20
- Added configurable CWT and CWV rates to customers, customer order slips, and sales invoices and updated related calculations and print output.

### Removed
- Removed obsolete company claims, company flags, company-scoped fields, and unused tables as part of the single-company architecture cleanup.

---

## [v3.2.1] - 2026-08-20

### Changed
- Updated Filpride Transaction Master Control batch rejournal so admins can run the process for a selected transaction type or for all supported transaction types in the existing sequence.

---

## [v3.2.0] - 2026-08-19

### Added
- Added a Filpride marketing approval stage for customer order slips, including marketing approver audit fields, a dedicated preview page, and the related database migration.
- Added redesigned dashboard priority and submission panels with role-aware approval queues, direct preview links, and responsive sidebar navigation support.
- Added Subsidiary Ledger trade fuel, commissionee, and hauler/freight report pages with Excel generation flows.
- Added `Supplier`, `Commission`, and `Hauler` values to the check voucher type enum for stronger trade report filtering.
- Added the Bienes company portal link to the login page portal switcher configuration.

### Changed
- Redesigned the user dashboard layout and quick-access sidebar behavior to improve mobile responsiveness, search, and navigation tracking.
- Moved the trade supplier fuel, trade supplier commissionee, and trade supplier hauler/freight report entry pages out of Accounts Payable Reports into Subsidiary Ledger Reports.
- Updated customer order slip routing and approval flow so newly submitted records go through marketing approval before CNC approval.
- Updated the start-of-month generated journal entry user label from `SYSTEM` to `SYSTEM GENERATED`.
- Updated the login page copy to make company portal switching clearer.

### Fixed
- Fixed subsidiary ledger trade fuel, commissionee, and hauler/freight reports to compute running balances correctly and prevent subtotal amounts from distorting grand totals.
- Fixed inventory and check voucher report outputs to use enum-based trade voucher type comparisons consistently, including supplier, commission, and hauler records.
- Fixed dashboard approval visibility, status labeling, company fallback handling, quick-access link detection, and navbar spacing across desktop and mobile layouts.
- Fixed the login portal navigation so the Bienes portal link resolves correctly.
- Removed the customer order slip edit restriction that blocked updates for posted periods in the current flow.

---

## [v3.1.1] - 2026-08-11

### Fixed
- Fixed the CV disbursement report format.
- Fixed the non-trade invoice report format.
- Fixed delivery receipt edit validation to restore the current reserved volume before checking remaining volume, preventing false over-allocation errors.
- Fixed the delivery receipt record lifting date prompt to show the supplier ATL number.
- Fixed accounts payable report supplier ATL output to use the supplier ATL number instead of the UPPI ATL number.

---

## [v3.1.0] - 2026-08-07

### Added
- Added the migration of blended product.

### Changed
- Modified the COS, DR, RR, AP and AR reports to adopt the changes.
---

## [v3.0.10] - 2026-08-03

### Changed
- Updated Filpride accounts payable purchase report, gross margin report, and AP report summaries and Excel exports to build product sections dynamically from the persisted transaction product names instead of fixed product buckets.
- Updated Filpride accounts receivable dispatch, sales, and COS summary report outputs to derive product columns from the persisted purchase order or customer order slip product names so historical product labels remain available even when the related product master navigation is missing or has changed.

### Fixed
- Fixed the Filpride sales report PDF and Excel summaries to keep per-customer-type and grand-total product totals keyed to `CustomerOrderSlip.ProductName`, preventing omitted or undercounted historical product amounts.
- Fixed the Filpride delivered dispatch and COS unserved-volume PDF and Excel summaries to use `PurchaseOrder.ProductName`, preserving product totals when the related product navigation is null.

---

## [v3.0.9] - 2026-07-28

### Changed
- Updated debit memo and credit memo locked-period adjustment snapshots to also store the related trade supplier from the underlying sales invoice delivery receipt purchase order when available.
- Updated Filpride sales invoice repository loading to include the related delivery receipt purchase order so supplier snapshot data is available during debit memo and credit memo approval processing.

---

## [v3.0.8] - 2026-07-28

### Added
- Added locked-period comparative adjustment support for approved debit memos and credit memos that affect prior sales invoice balances, including customer snapshot details and signed adjustment amounts in the sales comparative report dataset.

### Changed
- Updated Filpride debit memo and credit memo approval flows to automatically complete posting in the same transaction after approval, including creation of the related general ledger entries.
- Updated the Filpride debit memo and credit memo print actions to reflect the combined `Approve & Post` workflow for records pending finance approval.
- Updated the comparative sales adjustment filter to include debit memo and credit memo prior-sales effects alongside selling price adjustments.

---

## [v3.0.7] - 2026-07-28

### Added
- Added customer and supplier snapshot fields to locked-period adjustments so comparative adjustment records can retain the related party details used at the time the adjustment was recorded.

### Changed
- Updated locked-period adjustment creation flows for delivery receipt selling price, commission, freight, and receiving report unit cost updates to persist related customer and supplier snapshots when available.
- Updated the Filpride comparative adjustment PDF output to populate the existing `Customer` and `Supplier` columns from the stored locked-period adjustment snapshot fields.

---

## [v3.0.6] - 2026-06-10

### Added
- Added sub-account selection support to the Filpride Journal Voucher reclass create and edit flows, including selectable customer, supplier, bank account, and company sub-account records.

### Changed
- Updated Filpride Journal Voucher reclass entry handling to persist the selected sub-account type, record, and resolved sub-account name on each journal voucher detail line.

---

## [v3.0.5] - 2026-06-10

### Fixed
- Fixed the Filpride Sales Invoice print preview withholding tax and withholding VAT amount calculations to reuse the invoice net-of-VAT amount consistently.

---

## [v3.0.4] - 2026-06-09

### Changed
- Updated Filpride customer order slip creation to leave `ExpirationDate` blank for NPC customers as a temporary exception, while continuing to assign the standard 7-day expiration to other customers.

### Fixed
- Fixed the Filpride AP Monitoring Report export to include open purchase orders with outstanding balances from prior months, align topsheet grouping with the per-supplier worksheets, and compute unlifted quantities based on posted receiving reports through the selected month-end.
- Removed the Filpride purchase order listing restriction that hid the Admin void action for sub POs with zero received quantity and non-closed status.

---

## [v3.0.3] - 2026-06-06

### Added
- Added `EmployeeNumber` to the Filpride supplier master file so employee-category suppliers can store the employee reference directly in the supplier record.

### Changed
- Migrated Filpride employee-advance voucher flows to use `FilprideSupplier` records with `Category = Employee` as the standard payee foreign key instead of the separate employee linkage.
- Updated check voucher liquidation and related employee-advance selection flows to resolve employee advances through supplier-backed employee records.

### Removed
- Removed the check voucher `EmployeeId` linkage in favor of the standard `SupplierId` relationship plus an explicit employee-advance marker.

---

## [v3.0.2] - 2026-06-05

### Fixed
- Fixed Filpride customer order slip create and update flows to always persist `TotalAmount` from `Quantity * DeliveredPrice` instead of using the posted form value, preventing mismatched totals when the client-sent amount is stale or incorrect.

---

## [v3.0.1] - 2026-06-05

### Changed
- Added shared 4-decimal rounding helpers to the Filpride report controllers so derived numeric values can be normalized consistently before export.
- Updated Filpride accounts payable and accounts receivable report calculations to round derived raw values to 4 decimals before writing them to Excel or using them in report summaries and totals.

### Fixed
- Fixed report recalculation discrepancies caused by Excel displaying rounded values while storing higher-precision raw amounts for computed VAT, EWT, per-liter, and related derived fields.

---

## [v3.0.0] - 2026-06-04

### Added
- Added batch re-journal processing in Transaction Master Control for collection receipts, provisional receipts, debit memos, and credit memos.
- Added revised provisional receipt create, edit, and print support, including the remarks-field schema update.
- Added collection receipt detail loading in affected report and processing flows.
- Added the cleanup migration for removing unused Filpride tables after the reporting refactor.

### Changed
- Refactored Filpride inventory and re-journal handling to separate purchase GL posting from inventory processing, make the purchase GL posting async, and streamline inventory recalculation.
- Modified AP non-trade payable handling across trade and non-trade voucher flows, related forms, and report usage.
- Updated collection receipt deposit processing to use the clearing flow and revised due-date delay handling.

### Fixed
- Fixed inventory cost update journal-entry calculations and delivery receipt old-value computation.
- Fixed provisional receipt revision issues across the controller and Razor views.
- Fixed report/controller runtime issues encountered in collection receipt and accounts payable flows.
- Fixed trade payable report EWT calculations so topsheet and per-supplier outputs both use current-month per-receiving-report tax amounts consistently.
- Fixed profit and loss report sorting.
- Disabled the monthly-closure auto-reversal step for check vouchers without a DCR date.

### Removed
- Removed the old Filpride books and related report pages for cash receipt, disbursement, journal, purchase, sales, and transaction reports in SOA.

---

## [v2.9.0] - 2026-06-03

### Added
- Added locked-period adjustment recording for COS selling price, approved PO unit cost, commission, and freight changes.
- Added a reusable locked-period adjustment repository with a DTO request model for shared adjustment creation.
- Added separate comparative adjustment reports for commission and freight.

### Changed
- Revised the comparative report to use locked-period adjustments filtered by the selected month of `CreatedDate`, regardless of the original adjusted period.
- Updated comparative report output to show adjustment details including original period, document reference, old value, new value, signed adjustment amount, reason, and creator.

---

## [v2.8.1] - 2026-05-30

### Changed
- Rename the EWT ⇒ EWT Cert and WVAT ⇒ WVAT Cert in creation of CR

### Added
- Added validation to mark as required the uploading of attachment in CR if the EWT or WVAT has a value

---

## [v2.8.0] - 2026-05-29

### Changed
- Changed the API used when getting the holidays from Date.Nager to Calendarific
- Updated collection receipt deposit flow to calculate delay using DueDate + 1 as the comparison point
- Revised cost-of-money calculation to use payment components (cash, check, manager's check) instead of commission

### Added
- Added caching for the captured holidays based on the year to prevent bloating the API
- Added Deposited Date and Cleared Date columns to the collection receipt listing view
- Added ClearedDate tracking for collection receipts, with reset on return flow

---

## [v2.7.1] - 2026-05-25

### Fixed
- Fixed Filpride receiving report cost update entries for COD and prepaid purchase orders so Expanded Withholding Tax advance offsets are applied consistently during both incremental and reversal flows.
- Fixed Filpride receiving report cost update ledger entries to use the full net-of-VAT cost adjustment amount for related COGS and inventory sales postings.

---

## [v2.7.0] - 2026-05-25

### Added
- Added a Department Access configuration module for admins to manage per-action department access across Filpride entry modules.
- Added dynamic policy-based authorization backed by department access records, including the required repositories, authorization handler, policy provider, and database migrations.

### Changed
- Replaced hard-coded department authorization on Filpride entry actions with policy-based authorization for create, edit, preview, post, unpost, cancel, close, update, and related operational workflows.
- Added the Department Access admin navigation entry and updated the application version display to `v2.7.0`.

### Fixed
- Fixed Department Access listing search to avoid filtering on created and edited date fields.
- Fixed policy-based authorization so Admin users bypass department validation.
- Fixed repeated posting flows in affected modules by adding duplicate-post guards for records that were already posted.

---

## [v2.6.1] - 2026-05-19

### Changed
- Added duplicate-action guards to prevent reposting or re-approving records across affected Placement and Filpride posting workflows, including check vouchers, collection receipts, credit/debit memos, delivery receipts, journal vouchers, provisional receipts, purchase orders, receiving reports, sales invoices, and service invoices.
- Added duplicate-action guards for Filpride delivery receipt delivered and lifting-date recording flows to stop repeated processing once those actions have already been completed.

### Fixed
- Fixed the Sales Invoice posting closed-period validation message to say `Cannot post this record` instead of `Cannot unpost this record`.

---

## [v2.6.0] - 2026-05-19

### Added
- Added support for generating the Filpride inventory report for all products, including grouped product sections and per-product totals in the PDF and Excel outputs.

### Changed
- Updated the Filpride inventory report filters so product and PO selection can be left blank to generate all matching records for the selected month.

### Fixed
- Fixed Filpride dispatch report delivered `As Of` filtering to use `DeliveredDate` in the PDF and Excel outputs instead of the transaction date.
- Fixed Filpride dispatch report delivered `As Of` totals and summary sections to include only records delivered on the selected date.

---

## [v2.5.3] - 2026-05-18

### Changed
- Updated the Filpride dispatch report Delivered filter UI to use an explicit report mode selection for `As Of` and `Date Range`.
- Simplified the Filpride dispatch report date form so Delivered `As Of` uses a single date field and hides `Date To`.

### Fixed
- Fixed Filpride dispatch report Excel output to include the delivery receipt selling price from the related customer order slip after `PRODUCTS`.
- Fixed Filpride dispatch report date validation to align controller behavior with the selected Delivered report mode.

---

## [v2.5.2] - 2026-05-14

### Fixed
- Fixed Filpride trade check voucher advance setup to accumulate all available posted advance vouchers for COD and prepaid purchase orders instead of using only the first matching advance voucher.
- Fixed Filpride trade check voucher advance validation, posting, and reversal flows to support multiple referenced advance vouchers with combined available balances.

---

## [v2.5.1] - 2026-05-14

### Changed
- Expanded the `Export to AAS` navigation access in the shared layout for Filpride RCD users and admins.
- Revised the Filpride collection Excel report layout to show collection date, invoice date, check amount, EWT, WVAT, and previous/current/advance allocation columns.

### Fixed
- Fixed Filpride collection Excel totals and column placement for the revised export format, including voided receipt columns.
- Fixed Filpride collection Excel month-based allocation reporting for sales, service, and multiple-sales-invoice collections.

---

## [v2.5.0] - 2026-05-13

### Added
- Added Journal Voucher generation/report outputs for freight and commission updates.
- Added comparative report queue tracking for updated timestamps and duplicate-prevention support.

### Changed
- Finalized comparative report data processing and queue handling.
- Renamed the selling price Journal Voucher report view for consistency with the generated output.

### Fixed
- Fixed selling price GL record dates to follow the open-book check.
- Fixed commission and freight update flows to respect open-book validation.
- Fixed cost update flows to respect open-book validation.
- Fixed comparative report persistence behavior.

---

## [v2.4.0] - 2026-05-09

### Added
- Added deposited date to the Filpride collection Excel report.

### Changed
- Improved Filpride collection report export performance by using no-tracking/split queries and preloading multiple-sales-invoice details.
- Updated Filpride report Excel generation to use async package output.

### Fixed
- Fixed Filpride collection Excel report column alignment when void/cancel columns are shown.
- Fixed Filpride collection Excel report handling when no records are found.
- Fixed Dispatch Report date validation precedence for in-transit reports.

---

## [v2.3.1] - 2026-05-08
### Fixed
- Fixed inventory balance recalculation for purchase, sales, and cost update flows.
- Fixed inventory report beginning balance, average cost, total balance, and purchase order selection behavior.

---

## [v2.3.0] - 2026-03-04
### Added
- Added a navigation feature to provide an overview of tasks pending approval for CV and JV.

### Changed
- Implement enhanced amortization functionality to automatically generate a new JV each month.
- Remove the approval requirement for CV Invoice Payroll processing.

---

## [v2.2.0] - 2026-02-28
### Added
- Added quick access feature.
- Added new module for JV (Accrual, Amortization, and Reclass)
- Added approval flow for CV invoice and JV.
- Added unpost feature for JV.

### Changed
- Rename the prinout heading from "Invoicing" to "Invoicing / AP Voucher"

---

## [v2.1.2] - 2026-02-20
### Fixed
- Fixed CV payment showing not accurate payable amount.

---

## [v2.1.1] - 2026-02-18
### Fixed
- Fixed input type of payment to show the values in to 4 decimals.
- Fixed general apis to allow anonymous.

---

## [v2.1.0] - 2026-02-18
### Changed
- Redesign the CV Non Trade payment to accept partial payment.

---

## [v2.0.1] - 2026-02-13
### Fixed
- Fixed discrepancy due to rounding 4 decimals.

---

## [v2.0.0] - 2026-02-12
### Changed
- Upgrade version to.NET10.

---

## [v1.2.6] - 2025-01-17
### Added
- Implement the subaccount in journal voucher.

---

## [v1.2.5] - 2026-01-16
### Added
- Added default commissionee and commission rate to the customer file

### Changed
- Modified the date parameter needed when generating AR Per Customer.
- Revised the payroll invoice.

### Fixed
- Moved the otc fuel sales report to path correctly.

---

## [v1.2.4] - 2025-12-16
### Changed
- Modified the configuration of notification.js to low the cost of GCP.

---

## [v1.2.3] - 2025-12-04
### Added
- Added locking of database when creating new series no.

---

## [v1.2.2] - 2025-12-01
### Added
- Added journal entries for updating the commission and freight.

### Fixed
- Fixed atl booking card in dashboard not accurate.

---

## [v1.2.1] - 2025-11-29
### Changed
- Changed in to raw sql the query for getting the latest series, applied locking of row to prevent duplicate.

---

## [v1.2.0] - 2025-11-28
### Fixed
- Fixed redundant switch condition on the COS index.
- Fixed the CV Non-trade invoice to mark only the AP Non-Trade payable.

### Changed
- Username value when creating audit trail

---

## [v1.0.0] - 2025-11-28
### Added
- Initial implementation of **IBSWeb – Integrated Business System**.
- Added **N-Tier architecture** structure:
    - `IBS.DataAccess` for repositories and Unit of Work
    - `IBS.Models` for entity models
    - `IBS.DTOs` for data transfer objects
    - `IBS.Utility` for enums, constants, helpers
    - `IBS.Services` for business logic modules
    - `IBSWeb` for UI controllers and views
- Implemented **Chart of Accounts** module with hierarchical level support.
- Added **General Ledger**, **Journal Entry**, and posting logic.
- Implemented **role-based access control** (Admin, Accountant, User).
- Added **session-based authentication** support.
- Added reusable **JavaScript utilities** and global `site.js`.
- Implemented partials and modular views for accounting pages.
- Added database context configuration and initial EF Core integrations.
- Added basic **audit logging** for tracking user actions.
- Added initial documentation structure (README, repository organization).

### Changed
- Refactored repository methods to use **async/await** and cleaner LINQ.
- Improved data validation and error handling across the project.
- Updated folder naming and namespace conventions for consistency.

### Fixed
- Fixed issues in Chart of Accounts sorting and retrieval.
- Fixed session retrieval inconsistencies on user login.
- Fixed bugs in DataTables initialization and hidden column searching.
- Fixed authentication redirect issues in restricted pages.
