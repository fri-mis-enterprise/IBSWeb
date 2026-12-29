# Architecture

[Back to the guide](README.md)

IBSWeb is one ASP.NET Core MVC application on .NET 10 with a PostgreSQL database. Pages are Razor views with jQuery. There is no separate API or front-end project.

## How a request travels

```mermaid
flowchart LR
    B[Browser] --> M[Middleware]
    M --> C[Controller]
    C --> U[UnitOfWork and repositories]
    C --> S[Services]
    C --> D[ApplicationDbContext]
    U --> D
    S --> U
    S --> D
    D --> P[(PostgreSQL)]
```

1. **Middleware** checks the sign-in and maintenance mode, then the role or department permission.
2. **The controller** validates the form, opens a database transaction, and calls repositories or services.
3. **Repositories** hold the queries, the document numbers, and the ledger posting of each document.
4. **Services** hold work that spans several documents, such as closing a month.

Controllers also use `ApplicationDbContext` directly in many places. This is the existing pattern. New business rules should still go into a repository or service.

## Startup

Everything is wired in [Program.cs](../IBSWeb/Program.cs).

Settings are read in this order, and later sources win:

1. `appsettings.json`
2. `appsettings.{Environment}.json`
3. User secrets (Development only)
4. Environment variables

| Setting | Used for |
|---------|----------|
| `ConnectionStrings:DefaultConnection` | PostgreSQL |
| `Calendarific:ApiKey` | Philippine holidays. The app does not start without it |
| `Branding:*` | Company name, address, TIN, and logos. Checked at startup |
| `CompanyPortalLinks` | Links to the sister companies' sites |
| `GoogleCloudStorageBucketName`, `GCPStorageAuthFile` | Uploaded files |
| `EPPlus:ExcelPackage:License` | Excel export license |

Other startup choices that affect your code:

- `Npgsql.EnableLegacyTimestampBehavior` is on, and dates are saved as Philippine time without a time zone. Always use `DateTimeHelper.GetCurrentPhilippineTime()`, never `DateTime.Now`. The production server does not run on Philippine time.
- In Development, Razor views are recompiled when you save them.
- In Production, the keys that protect login cookies are stored in Google Cloud Storage, so users stay signed in after a new deployment.

## Database access

### Context

[ApplicationDbContext](../IBS.DataAccess/Data/ApplicationDbContext.cs) holds every table and the Identity tables.

- Names in the database are snake_case: `FilprideDeliveryReceipts` becomes `filpride_delivery_receipts`.
- Money and quantities are `numeric(18,4)`.
- Status columns are **text**, written with `nameof`, for example `nameof(DRStatus.Invoiced)`. Renaming an enum value therefore breaks existing rows. It needs a data update.
- Most foreign keys use `Restrict`, so a record that is in use cannot be deleted.
- Document numbers have unique indexes.
- Transaction tables inherit `BaseEntity`, which has the Created, Edited, Posted, Canceled, and Voided by/date columns.
- Sales invoices, service invoices, receiving reports, delivery receipts, and check vouchers use PostgreSQL's `xmin` column to detect two people saving at once. The second save fails with `DbUpdateConcurrencyException`.

**Hidden filters.** Some tables are filtered automatically:

| Table | Rows you get by default |
|-------|--------------------------|
| Chart of accounts | Accounts that are not hidden |
| Monthly NIBIT, GL period balance, GL sub-account balance | Valid rows only (reopening a month makes rows invalid) |

Add `IgnoreQueryFilters()` when a total must include hidden accounts.

### Repositories and UnitOfWork

- `IUnitOfWork` is the only repository entry point registered for controllers. [UnitOfWork](../IBS.DataAccess/Repository/UnitOfWork.cs) creates every repository itself, so a new repository must be added there.
- [Repository&lt;T&gt;](../IBS.DataAccess/Repository/Repository.cs) is the base class.

Three behaviors surprise new developers:

1. **`AddAsync`, `RemoveAsync`, and `RemoveRangeAsync` save immediately.** They call `SaveChangesAsync`, which saves *every* pending change in the context, not only the new row. This is why actions open a transaction first.
2. **`GetAllQuery` does not track changes.** Editing a row from it saves nothing. Use `GetAsync` for a row you will edit.
3. **`GetAsync` is overridden in most repositories** to load related records. Check the override before assuming a related record is loaded.

## Signing in and permissions

Every page requires a signed-in user unless it is marked `[AllowAnonymous]`. Two systems decide what a signed-in user can do.

### 1. Roles: who approves

Used for approvals and Admin tools: `[Authorize(Roles = "FinanceManager, Admin, HeadApprover")]`.

Roles named in the code: `Admin`, `HeadApprover`, `MarketingSupervisor`, `CncManager`, `OperationManager`, `FinanceManager`, `AccountingManager`, `ManagementAccountingManager`. The spelling must match the role in the database.

### 2. Department access: who can use a function

Used for creating, editing, posting, and similar actions:

```csharp
[Authorize(Policy = nameof(CustomerOrderSlip.CustomerOrderSlipCreate))]
```

```mermaid
flowchart LR
    A[Policy name on the action] --> B[DynamicPolicyProvider]
    B --> C[(DepartmentAccesses table)]
    C --> D[DepartmentHandler]
    D -->|Admin| OK[Allowed]
    D -->|user's department is listed| OK
    D -->|anything else| NO[Access denied]
```

- Policy names are the enum values in [DepartmentAccessEnum.cs](../IBS.Models/Enums/DepartmentAccessEnum.cs).
- An Admin sets the departments in **Department Access** (`DepartmentAccessConfigurationController`).
- **With no row in the table, only Admin gets in.** This is the usual reason a new function shows "Access denied" for everyone else.

### Accounts and maintenance mode

- Login cookies last 7 days. The account is checked on every request, so deactivating a user signs them out at once.
- `ApplicationSignInManager` stops inactive users from signing in.
- `MaintenanceMiddleware` signs out everyone except Admin while the `MaintenanceMode` row in `AppSettings` is `true`. Admins switch it on the Maintenance page.

## Screens

### List pages

A list page has two actions: `Index` returns the view, and a POST action such as `GetCustomerOrderSlips` returns one page of rows to DataTables.

- The column `name` in the JavaScript must match a property name in the C# query, because sorting uses it as text (`OrderBy($"{columnName} {sortDirection}")`). A wrong name fails only when the user sorts that column.
- The cards on Home open a list with a `filterType`. It is kept as a claim on the user (`UpdateFilterTypeClaim`, `GetCurrentFilterType`), so the list stays filtered after saving.

### Actions that change data

Almost every one follows this shape. Copy it from a nearby action:

```csharp
[HttpPost]
[ValidateAntiForgeryToken]
[Authorize(Policy = nameof(SalesInvoice.SalesInvoicePost))]
public async Task<IActionResult> Post(int id, CancellationToken cancellationToken)
{
    // 1. Load the record. Stop if it is missing or already posted.
    // 2. Stop if the period is locked.
    await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

    try
    {
        // 3. Change the record and post the entries.
        // 4. Add a FilprideAuditTrail row.
        await _unitOfWork.SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        TempData["success"] = "Sales Invoice has been Posted.";
        return RedirectToAction(nameof(Print), new { id });
    }
    catch (Exception ex)
    {
        await transaction.RollbackAsync(cancellationToken);
        // 5. Log the error and show it.
        TempData["error"] = ex.Message;
        return RedirectToAction(nameof(Index));
    }
}
```

Actions that change data must be POST with an antiforgery token. Buttons outside a form use the `postWithToken(url)` helper.

### Shared front-end code

| File | What it gives you |
|------|-------------------|
| [site.js](../IBSWeb/wwwroot/js/site.js) | `showAlert`, `showConfirm`, `showLoadError`, `postWithToken`, `roundToFour`, `scaleEntriesBalanced` |
| [spinner.js](../IBSWeb/wwwroot/js/spinner.js) | Loading spinner, and blocks a second submit of the same form |
| [_Notification.cshtml](../IBSWeb/Views/Shared/_Notification.cshtml) | Shows `TempData` messages: `success`, `error`, `warning`, `info`, `Denied` |
| [_Layout.cshtml](../IBSWeb/Views/Shared/_Layout.cshtml), [_Navbar.cshtml](../IBSWeb/Views/Shared/_Navbar.cshtml) | Page frame and main menu |

Use `showAlert` and `showConfirm`, not the browser's `alert` and `confirm`. Libraries are served from `wwwroot/lib` and listed in [libman.json](../IBSWeb/libman.json).

## Reports

Report actions are in the `Filpride` area. Most build an Excel file with EPPlus, and larger queries are in `ReportRepository`. The Statement of Account is a printable page.

| Controller | Reports |
|------------|---------|
| `AccountsPayableReportController` | Purchases, purchase orders, trade and hauler payables, CV disbursement, gross margin, liquidation, AP monitoring |
| `AccountsReceivableReport` | Sales, invoices, collections, aging, AR per customer, Statement of Account, COS and dispatch |
| `GeneralLedgerReportController` | General ledger by transaction and by account, plus price, cost, freight, and commission updates to locked periods |
| `SubsidiaryLedgerReportController` | Subsidiary ledger, with a reconciliation to the general ledger |
| `FinancialReportController` | Trial balance, profit and loss, balance sheet, retained earnings, level one |
| `InventoryReportController` | Inventory movement |
| `ComparativeReportController` | Comparison that includes changes made after a period was locked |

`AccountsReceivableReport.cs` has no "Controller" at the end of its name. That is not a mistake in this table.

## Notifications

`NotificationRepository` saves notifications in the database. `NotifyApproversAsync(role, document)` sends "... is waiting for your approval." to every active user with that role. The browser asks for the unread count every five minutes.

Real-time notification is **not active**. SignalR is registered and `NotificationHub` exists, but `MapHub` is never called and no page connects to it.

## Uploaded files

Use `ICloudStorageService` for every upload.

| Environment | Where files go |
|-------------|----------------|
| Development | `IBSWeb/wwwroot/files` |
| Production | Private Google Cloud Storage bucket, opened through signed links that expire after 30 minutes |

Save the file **name** in the database, not the link, because links expire.

## Scheduled jobs

The app does not run timers. An outside scheduler must call these addresses:

| Call | What it does | How often |
|------|--------------|-----------|
| `POST /api/daily-service` | Marks COS past their expiration date as Expired | Daily |
| `POST /api/start-of-the-month-service` | Sends notices about unlifted DRs, journal vouchers, and transaction fees | Start of the month |

The scheduler setup is not in this repository. **If COS stop expiring, check the scheduler first.**

## Logs and audit trail

- **Serilog** writes application errors and requests. In Production, read them in Google Cloud Logging.
- **Audit trail** records who did what to a document (`FilprideAuditTrail`). Admins read it under Utility > Audit Trail. Every action that changes data must add a row.

`GET /health` answers without a login and can be used for uptime checks. It does not test the database.
