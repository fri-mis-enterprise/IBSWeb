# Maintenance guide

[Back to the guide](README.md)

How to change, release, and support IBSWeb. The coding rules are in [AGENTS.md](../AGENTS.md) and `.editorconfig`.

- [Common changes](#common-changes)
- [Before you send a pull request](#before-you-send-a-pull-request)
- [Release and deploy](#release-and-deploy)
- [Finding the cause of a problem](#finding-the-cause-of-a-problem)
- [Known problems](#known-problems)
- [Special names in the code](#special-names-in-the-code)
- [Code that is not used](#code-that-is-not-used)
- [Handover checklist](#handover-checklist)

## Common changes

### Add a field to a document

1. Add the property to the entity in `IBS.Models/Filpride`, and to its view model if the screen uses one.
2. Create the migration from the `IBSWeb` folder:

   ```powershell
   dotnet ef migrations add AddRemarksToSalesInvoice --project ../IBS.DataAccess --startup-project .
   ```

3. **Read the generated migration.** Make sure it changes only what you meant, and that existing rows get a sensible value.
4. Add the field to the Create, Edit, and Print views, and to the save code of both Create and Edit.
5. Check the list page, Excel exports, and reports that show the document.

### Add a permission

1. Add a value to the module's enum in `DepartmentAccessEnum.cs`, for example `SalesInvoiceExport`.
2. Put it on the action: `[Authorize(Policy = nameof(SalesInvoice.SalesInvoiceExport))]`.
3. After deploying, an Admin sets the allowed departments on the Department Access page. Until then only Admin can use it.

For a new **module**, also add it to `AccessModule`, and to the list of modules in `DepartmentAccessConfigurationController`.

Renaming an existing value breaks its saved setting, because the name is the key in the database.

### Add a product

A product needs both data and code. Adding it only on the Product page makes posting fail with "Invalid product code".

1. Add its sales, cost, inventory, freight, and commission accounts to the chart of accounts.
2. Add its code to the five account methods in `Repository<T>`: `GetSalesAccountTitle`, `GetCogsAccountTitle`, `GetInventoryAccountTitle`, `GetFreightAccount`, and `GetCommissionAccount`.
3. Test one full cycle, from PO to collection.

### Change a posting rule

1. Find the `PostAsync` of the document in its repository. See [where the code is](accounting.md#what-each-document-posts).
2. Check the other places that repeat the rule: price and cost updates, debit and credit memos, and re-journal.
3. Test Vatable, Zero-Rated, and Exempt customers, with and without withholding.
4. Compare the entries with Accounting before releasing.
5. Decide with Accounting what happens to entries that are already posted.

### Add an action that changes a document

Copy a nearby action and keep all of these:

- [ ] `[HttpPost]`, `[ValidateAntiForgeryToken]`, and a role or policy
- [ ] A check of the document's **current status on the server**. Hiding the button is not enough
- [ ] A period-lock check
- [ ] One database transaction with rollback
- [ ] An audit trail row
- [ ] A notification, if someone must approve next

### Add a report

1. Add the query to `ReportRepository`, unless it is very small.
2. Add the action to the matching report controller, and its page and menu link in `_Navbar.cshtml`.
3. Copy the date checks and Excel layout from a report in the same controller.
4. Decide how voided and canceled documents and `BEG` numbers should appear.
5. For totals from the ledger, use `IgnoreQueryFilters()` if hidden accounts must be included.

### Change who approves

Change the role on the action, the `NotifyApproversAsync` call, the Home dashboard in `HomeController`, the button in the view, the Help page, and the [approval table](business-workflows.md#who-approves-what).

## Before you send a pull request

```powershell
dotnet build "Integrated Business System.sln"
```

```powershell
dotnet test IBS.Tests/IBS.Tests.csproj
```

- Warnings count as errors in every project except the tests.
- GitHub runs the tests on every pull request to `dev-branch` and `master`.
- The tests cover rounding and a few calculators only. **Posting, approvals, and month-end have no automated tests**, so try the full workflow by hand on a test database.
- Add your change under `[Unreleased]` in the CHANGELOG.

## Release and deploy

1. Set the new version in `IBSWeb/IBSWeb.csproj`, and turn `[Unreleased]` in the CHANGELOG into `[vX.Y.Z] - YYYY-MM-DD`.
2. Read the release's Deployment notes in the CHANGELOG for required migrations or settings.
3. Back up the production database.
4. **Apply the migrations yourself.** The deployment does not run them. To review the SQL first, run this from the `IBSWeb` folder:

   ```powershell
   dotnet ef migrations script --idempotent --project ../IBS.DataAccess --startup-project . --output migration.sql
   ```

5. Deploy. [cloudbuild.yaml](../IBSWeb/cloudbuild.yaml) builds the Docker image and deploys it to Google Cloud Run.
6. Check `/health`, sign in, and open one list and one report.

The connection string and the Calendarific key come from Google Secret Manager in production. The Cloud Build trigger itself is set up in Google Cloud, not in this repository.

Each company has its own deployment and database. Repeat the release for each one that should receive it.

**Several copies of the app can run at once**, and a copy can stop when nobody uses it. Do not keep important data in memory or on the server's disk.

## Finding the cause of a problem

| Symptom | Look at |
|---------|---------|
| App does not start: Calendarific message | `Calendarific:ApiKey` is missing |
| App does not start: "Branding configuration is incomplete" | A `Branding` setting is missing |
| "Access denied" for everyone except Admin | The action has no Department Access row |
| "Access denied" for one user | The user's department or role |
| A button is missing | The document's status, the user's role, or a locked period |
| "period ... is already closed" | The month is locked for that module |
| "Account title ... not found" | The account number was changed, hidden, or is not at level 4 or 5 |
| "Invalid product code" | See [add a product](#add-a-product) |
| "Debit and Credit is not equal" | Rounding or a missing line in the posting method |
| Duplicate document number error | Two users saved together. Try again |
| `DbUpdateConcurrencyException` | Someone else changed the same record. Reload and try again |
| Error only when sorting a list | The DataTables column `name` does not match a C# property |
| COS do not expire | The outside scheduler is not calling `/api/daily-service` |
| Clearing a collection fails with a holiday message | Calendarific is down or its limit was reached |
| Closing fails with "still unlifted DRs" | A DR in that month has no lifting date |
| Subsidiary ledger differs from general ledger | An entry has no sub-account. The Excel export shows these on one line |

To trace one document, search `FilprideGeneralLedgerBooks` by `Reference` for its entries, and the Audit Trail page by document number for its history.

## Known problems

Found while writing this guide in December 2026. None of these is fixed yet.

| Problem | Effect | Where |
|---------|--------|-------|
| Batch ReJournal ignores locked and closed months | Ledger entries can change after the financial reports were released | `TransactionMasterControlService.ReJournalAllAsync` |
| Posting a JV does not check that it was approved | The page hides the button, but the server accepts the request | `JournalVoucherController.Post` |
| Approving a DR does not check that it is waiting for approval | A repeated request can return a finished DR to `PendingDelivery` | `DeliveryReceiptController.Post` |
| Closing needs only one locked module | A month can be closed while other modules still accept changes | `MonthlyClosureService.CloseAsync` |
| Reopening keeps the generated JVs and reversals, and closing again does not rebuild them | They can disagree with a source JV that was changed in between | `MonthlyClosureService.OpenAsync` |
| Voided and canceled DRs still count against the customer's credit | The available credit shown on a COS is too low until the month ends | `CustomerOrderSlipRepository.GetCustomerCreditBalance` |
| Lock and close notices go to one user name in the code | After that person leaves, nobody is notified | `NotifyAdminAsync` in `MonthlyPeriodController` and `PostedPeriodController` |

## Special names in the code

Some rules depend on a name saved in the database. **Renaming these records changes how the system behaves.**

| Name | Rule | Where |
|------|------|-------|
| Service `TRANSACTION FEE` | No VAT or withholding, and reverses the linked DR | `ServiceInvoiceController`, `TransactionMasterControlService` |
| Suppliers starting with `MNVP` | Check vouchers post nothing to the ledger | `CheckVoucherRepository` |
| Two customers | COS expiration of 14 days, or none | `CustomerOrderSlipController.Create` |
| BIR, SSS, PhilHealth, and Pag-IBIG suppliers (full agency names) | Found by name for taxes and payroll contributions | Non-trade and payroll invoice controllers |
| Account titles containing `Prior Period` | Treated as prior period adjustments at closing | `MonthlyClosureService` |

## Code that is not used

Do not build on these. They look active but are not.

- `NotificationHub`, the `HubConnections` table, and the SignalR script (real-time notices)
- `IGoogleDriveService`
- `DepartmentAuthorizeAttribute`. Use policies instead
- `LogMessages` table
- `UpdateJournalEntriesForCostOfGoodsSoldAsync` in `InventoryRepository`
- `AutoReversalForCvWithoutDcrDate` in `MonthlyClosureService`

Some notes in `AGENTS.md` are also outdated: it says there is no test project, and it mentions a `Bienes` area that no longer exists.

## Handover checklist

These are not in the repository. Get them from the current maintainer:

- [ ] GitHub access to the repository
- [ ] Google Cloud access: Cloud Run, Cloud Build, Cloud SQL, Secret Manager, Storage, Logging
- [ ] The Cloud Build trigger and the scheduler jobs for the two `/api` addresses
- [ ] Calendarific account
- [ ] A test database, and how backups are made and restored
- [ ] An Admin account in each company's site
- [ ] The list of company sites and which version each one runs
- [ ] A contact in Accounting who can confirm posting and month-end results
