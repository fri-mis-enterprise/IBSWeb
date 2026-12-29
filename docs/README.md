# IBSWeb Developer Guide

This guide is for the programmer who takes over IBSWeb. It explains what the system does, how the code is organized, how a transaction becomes an accounting entry, and what to watch out for when changing it.

It describes the code as of December 2026 (version 5.7.4 plus the `[Unreleased]` section of the [CHANGELOG](../CHANGELOG.md)). When this guide and the code disagree, the code is right. Please fix the guide.

## Reading order

| # | File | Read it when |
|---|------|--------------|
| 1 | This page | First day: what the system is, and how to run it |
| 2 | [Architecture](architecture.md) | Before your first code change |
| 3 | [Business workflows](business-workflows.md) | Before changing any transaction screen |
| 4 | [Accounting and month-end](accounting.md) | Before touching posting, inventory, reports, or closing |
| 5 | [Maintenance guide](maintenance-guide.md) | When adding a feature, releasing, or fixing a problem |

Two other sources are worth knowing:

- The **Help page inside the app** (`/User/Help`, source in [Help/Index.cshtml](../IBSWeb/Areas/User/Views/Help/Index.cshtml)) explains the same workflows from the user's side.
- [AGENTS.md](../AGENTS.md) holds the coding rules for this repository. They apply to people as well as to coding agents.

## What the system does

IBSWeb is the business and accounting system of a fuel trading company. It follows an order from the customer's request to the financial statements:

```mermaid
flowchart LR
    COS[Customer Order Slip] --> ATL[Authority To Load]
    PO[Purchase Order] --> COS
    ATL --> DR[Delivery Receipt]
    DR -->|lifting date| RR[Receiving Report]
    DR -->|delivered| SI[Sales Invoice]
    SI --> CR[Collection Receipt]
    RR --> CV[Check Voucher]
    CV --> DCR[Disbursement]
    DR --> GL[(General Ledger)]
    RR --> GL
    CR --> GL
    CV --> GL
    GL --> FS[Financial reports and closing]
```

In words: a customer's order is approved, a supplier's purchase order is assigned to it, the loading is booked, and the product is lifted and delivered. Then the customer is invoiced and pays, and the supplier, hauler, and commissionee are paid. Every step that moves money or stock writes to the general ledger.

### One code base, one company per deployment

The transaction code lives in an area called `Filpride`, and most table and class names start with `Filpride`. The company name, logo, address, and TIN shown on screens and printed documents come from the `Branding` section of [appsettings.json](../IBSWeb/appsettings.json). Sister companies run separate deployments. The `CompanyPortalLinks` setting only holds links to those other sites. There is no company switch inside one database.

## Run it on your machine

### You need

- .NET 10 SDK
- PostgreSQL
- An IDE (Visual Studio, Rider, or VS Code)
- A **copy of a test database**. See the warning in step 3
- A [Calendarific](https://calendarific.com) API key, used to read Philippine holidays

### Steps

1. Clone the repository and switch to `dev-branch`, which is the target for pull requests.

2. Store your settings as user secrets so they never reach Git:

   ```powershell
   dotnet user-secrets set "Calendarific:ApiKey" "<your key>" --project IBSWeb
   ```

   ```powershell
   dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Database=<db>;Username=<user>;Password=<password>" --project IBSWeb
   ```

   The app **stops at startup** when `Calendarific:ApiKey` is empty. It is empty in `appsettings.json` on purpose.

3. Restore the test database, then apply any newer migrations:

   ```powershell
   cd IBSWeb
   ```

   ```powershell
   dotnet tool restore
   ```

   ```powershell
   dotnet ef database update --project ../IBS.DataAccess --startup-project .
   ```

   > **An empty database is not enough.** The migrations create tables only. They do not add users, roles, the chart of accounts, companies, or products. Every page needs a signed-in user, and only an Admin can create users, so you cannot create the first user from the browser.

4. Go back to the repository root and run the app:

   ```powershell
   dotnet run --project IBSWeb --launch-profile https
   ```

   It opens at `https://localhost:7222` (or `http://localhost:5073` with the `http` profile).

5. Run the tests:

   ```powershell
   dotnet test IBS.Tests/IBS.Tests.csproj
   ```

In Development, uploaded files are saved in `IBSWeb/wwwroot/files` instead of Google Cloud Storage, so you do not need a Google account to work locally.

**Before you run any command that changes data, check which database your connection string points to.**

## Solution map

| Project | Holds | Look here for |
|---------|-------|---------------|
| `IBSWeb` | Controllers, Razor views, JavaScript, `Program.cs` | Screens, request handling, Excel reports |
| `IBS.Services` | Business services | Month-end close, re-journal, file storage, access policies, scheduled jobs |
| `IBS.DataAccess` | `ApplicationDbContext`, repositories, migrations | Posting to the ledger, document numbers, inventory, queries |
| `IBS.Models` | Entities, view models, enums | Table columns, statuses, permission names |
| `IBS.DTOs` | Small transport classes | Data passed between layers |
| `IBS.Utility` | Helpers and constants | VAT and rounding, dates, withholding rates |
| `IBS.Tests` | xUnit tests | Tests for calculators and rounding |

The web project is split into areas:

| Area | Purpose |
|------|---------|
| `Filpride` | Transactions, master files, reports, and period closing |
| `User` | Home dashboard, notifications, Help, products, companies |
| `Admin` | Users, roles, maintenance mode, audit trail |
| `Identity` | Login and account pages |

## Glossary

Know these before reading the code.

| Term | Meaning |
|------|---------|
| **COS** | Customer Order Slip. The customer's order: product, quantity, price, terms |
| **ATL** | Authority To Load. Permission to load the product at the depot. One ATL can cover several COS |
| **DR** | Delivery Receipt. One delivery to a customer. **The sale is recorded when it is marked delivered** |
| **RR** | Receiving Report. The purchase side of a lifting. The system creates it when the lifting date is recorded |
| **PO** | Purchase Order to a supplier |
| **SI** | Sales Invoice for a delivered DR |
| **SV** | Service Invoice, for non-fuel income |
| **CR** | Collection Receipt. A customer payment against an SI or SV |
| **PR** | Provisional Receipt. Money received that is not yet tied to an invoice |
| **DM / CM** | Debit Memo and Credit Memo. Raise or lower a customer's invoice |
| **CV** | Check Voucher. A payment to a supplier, hauler, commissionee, employee, or other payee |
| **Trade / non-trade** | Trade CVs pay for fuel, freight, and commission. Non-trade CVs pay for everything else |
| **JV** | Journal Voucher. A manual ledger entry: liquidation, accrual, amortization, or reclass |
| **DCP / DCR** | Two dates on a CV, set on the Disbursement page. DCP comes first. DCR is used as the clearing date in the ledger reports |
| **EWT** | Expanded withholding tax that the company withholds from the payee |
| **CWT / CWV** | Creditable withholding tax and VAT that the customer withholds from the company |
| **NIBIT** | The monthly net income record, saved at month-end close |
| **Posted period** | A month locked for one module |
| **Closed period** | A month whose balances were computed and saved for the financial reports |
| **OM / FM / CNC** | Operation Manager, Finance Manager, and Credit and Collection approvers |
| **Commissionee** | A person or company paid a commission per liter |
| **Documented / Undocumented** | Two separate number series for the same document, for example `DR` and `DRU` |
