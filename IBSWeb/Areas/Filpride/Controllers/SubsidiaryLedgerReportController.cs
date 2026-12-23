using System.Security.Claims;
using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models.Enums;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.ViewModels;
using IBS.Models;
using IBS.Utility.Constants;
using IBS.Utility.Helpers;
using IBS.Utility;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml.Style;
using OfficeOpenXml;
using Color = System.Drawing.Color;

namespace IBSWeb.Areas.Filpride.Controllers
{
    [Area(nameof(Filpride))]
    [Authorize]
    public class SubsidiaryLedgerReportController: Controller
    {
        private readonly ApplicationDbContext _dbContext;

        private readonly UserManager<ApplicationUser> _userManager;

        private readonly IUnitOfWork _unitOfWork;

        private readonly ILogger<SubsidiaryLedgerReportController> _logger;

        private const string _apNonTradeAccount = "201020200";
        private const string _apTradeAccount = "201010100";
        private const string _arTradeAccount = "101020100";
        private const string _advancesToSupplierAccount = "101060100";
        private const string _advancesToEmployeeAccount = "101020400";

        private static readonly string[] _supplierEntries =
        [
            "501010100",
            "501010200",
            "501010300",
            "101040100",
            "101040200",
            "101040300"
        ];

        private static readonly string[] _haulerEntries =
        [
            "502010100",
            "502010200",
            "502010300",
            "101060200",
            "201030220"
        ];

        private static readonly string[] _commissionEntries =
        [
            "503010100",
            "503010200",
            "503010300",
            "201030240"
        ];

        public SubsidiaryLedgerReportController(ApplicationDbContext dbContext,
            UserManager<ApplicationUser> userManager,
            IUnitOfWork unitOfWork,
            ILogger<SubsidiaryLedgerReportController> logger)
        {
            _dbContext = dbContext;
            _userManager = userManager;
            _unitOfWork = unitOfWork;
            _logger = logger;
        }

        private string GetUserFullName()
        {
            return User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value
                   ?? User.Identity?.Name!;
        }

        private async Task<Dictionary<int, string>> GetSupplierCategoryLookupAsync(
            IEnumerable<FilprideGeneralLedgerBook> ledgerEntries,
            CancellationToken cancellationToken)
        {
            var supplierIds = ledgerEntries
                .Where(gl => gl.SubAccountType == SubAccountType.Supplier && gl.SubAccountId.HasValue)
                .Select(gl => gl.SubAccountId!.Value)
                .Distinct()
                .ToList();

            if (supplierIds.Count == 0)
            {
                return [];
            }

            return await _dbContext.FilprideSuppliers
                .AsNoTracking()
                .Where(supplier => supplierIds.Contains(supplier.SupplierId))
                .ToDictionaryAsync(supplier => supplier.SupplierId, supplier => supplier.Category, cancellationToken);
        }

        private static string? GetSubAccountTypeDisplay(FilprideGeneralLedgerBook ledgerEntry,
            IReadOnlyDictionary<int, string> supplierCategories)
        {
            if (!ledgerEntry.SubAccountType.HasValue)
            {
                return null;
            }

            if (ledgerEntry.SubAccountType != SubAccountType.Supplier)
            {
                return ledgerEntry.SubAccountType.Value.ToString();
            }

            var category = ledgerEntry.SubAccountId.HasValue
                ? supplierCategories.GetValueOrDefault(ledgerEntry.SubAccountId.Value)
                : null;

            return string.IsNullOrWhiteSpace(category)
                ? nameof(SubAccountType.Supplier)
                : $"{nameof(SubAccountType.Supplier)} - {category}";
        }

        private sealed record SubAccountKey(SubAccountType? Type, int? Id);

        private static SubAccountKey GetSubAccountKey(SubAccountType? type, int? id)
        {
            return type.HasValue && id.HasValue
                ? new SubAccountKey(type, id)
                : new SubAccountKey(null, null);
        }

        private static void WriteAccountTotalRow(ExcelWorksheet worksheet, int row, string accountNo, string label,
            decimal debit, decimal credit, decimal monthToDate, decimal balance)
        {
            worksheet.Cells[row, 5].Value = accountNo;
            worksheet.Cells[row, 6].Value = label;
            worksheet.Cells[row, 9].Value = debit;
            worksheet.Cells[row, 10].Value = credit;
            worksheet.Cells[row, 11].Value = monthToDate;
            worksheet.Cells[row, 12].Value = balance;
            worksheet.Cells[row, 9, row, 12].Style.Numberformat.Format = "#,##0.00";

            using var range = worksheet.Cells[row, 1, row, 12];
            range.Style.Font.Bold = true;
            range.Style.Fill.PatternType = ExcelFillStyle.Solid;
            range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
        }

        #region -- Generate Subsidiary Ledger as Excel File

        [HttpGet]
        public async Task<IActionResult> SubsidiaryLedgerReport()
        {
            var viewModel = new SubsidiaryLedgerReportViewModel
            {
                ChartOfAccounts = await _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .Where(coa => !coa.HasChildren)
                    .OrderBy(coa => coa.AccountNumber)
                    .Select(s => new SelectListItem
                    {
                        Value = s.AccountNumber + " " + s.AccountName,
                        Text = s.AccountNumber + " " + s.AccountName
                    })
                    .ToListAsync(),
            };

            return View(viewModel);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateSubsidiaryLedgerExcelFile(SubsidiaryLedgerReportViewModel model, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid || model.DateFrom == default || model.DateTo == default)
            {
                TempData["warning"] = "Please enter a valid Date From and Date To.";
                return RedirectToAction(nameof(SubsidiaryLedgerReport));
            }

            try
            {
                var dateFrom = model.DateFrom;
                var dateTo = model.DateTo;

                if (dateFrom > dateTo)
                {
                    throw new ArgumentException("Date From must not be greater than Date To!");
                }

                var selectedAccountNo = string.IsNullOrWhiteSpace(model.AccountNo)
                    ? null
                    : model.AccountNo.Trim().Split(' ', 2)[0];
                var selectedAccount = selectedAccountNo is null
                    ? null
                    : await _unitOfWork.FilprideChartOfAccount.GetAsyncIgnoreQueryFilters(
                        coa => coa.AccountNumber == selectedAccountNo, cancellationToken);

                if (selectedAccountNo is not null && selectedAccount is null)
                {
                    TempData["warning"] = "The selected account was not found.";
                    return RedirectToAction(nameof(SubsidiaryLedgerReport));
                }

                var leafAccountNumbers = _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .Where(coa => !coa.HasChildren)
                    .Select(coa => coa.AccountNumber);
                var subsidiaryLedgerByAccountNo = await _dbContext.FilprideGeneralLedgerBooks
                    .Where(g => g.Date >= dateFrom && g.Date <= dateTo
                        && (selectedAccountNo == null ? leafAccountNumbers.Contains(g.AccountNo) : g.AccountNo == selectedAccountNo))
                    .ToListAsync(cancellationToken);

                if (subsidiaryLedgerByAccountNo.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(SubsidiaryLedgerReport));
                }

                var supplierCategories = await GetSupplierCategoryLookupAsync(subsidiaryLedgerByAccountNo, cancellationToken);
                var accountNumbers = subsidiaryLedgerByAccountNo
                    .Select(g => g.AccountNo)
                    .Where(a => !string.IsNullOrEmpty(a))
                    .Distinct()
                    .ToList();

                var accounts = await _unitOfWork.FilprideChartOfAccount
                    .GetAllAsyncIgnoreQueryFilters(a => accountNumbers.Contains(a.AccountNumber!), cancellationToken);

                var accountDictionary = accounts
                    .Where(a => !string.IsNullOrEmpty(a.AccountNumber))
                    .ToDictionary(a => a.AccountNumber!, a => a);

                // Monthly closure saves only sub-accounts that moved that month, so derive beginning balances from the ledger.
                var beginningBalancesByAccountNo = (await _dbContext.FilprideGeneralLedgerBooks
                        .Where(g => g.Date < dateFrom && accountNumbers.Contains(g.AccountNo))
                        .GroupBy(g => new { g.AccountNo, g.SubAccountType, g.SubAccountId })
                        .Select(g => new
                        {
                            g.Key.AccountNo,
                            g.Key.SubAccountType,
                            g.Key.SubAccountId,
                            SubAccountName = g.Max(x => x.SubAccountName),
                            NetDebit = g.Sum(x => x.Debit - x.Credit)
                        })
                        .ToListAsync(cancellationToken))
                    .ToLookup(b => b.AccountNo);
                var subAccountNames = await ResolveSubAccountNamesAsync(subsidiaryLedgerByAccountNo, cancellationToken);

                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("SubsidiaryLedger");

                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "SUBSIDIARY LEDGER";
                mergedCells.Style.Font.Size = 13;
                mergedCells.Style.Font.Bold = true;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Account No:";
                worksheet.Cells["A4"].Value = "Account Name:";
                worksheet.Cells["A5"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom:yyyy-MM-dd} - {dateTo:yyyy-MM-dd}";
                worksheet.Cells["B3"].Value = selectedAccount?.AccountNumber;
                worksheet.Cells["B4"].Value = selectedAccount?.AccountName ?? "All accounts";
                worksheet.Cells["B5"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date";
                worksheet.Cells["B7"].Value = "Module";
                worksheet.Cells["C7"].Value = "Reference";
                worksheet.Cells["D7"].Value = "Particular";
                worksheet.Cells["E7"].Value = "Account No";
                worksheet.Cells["F7"].Value = "Account Name";
                worksheet.Cells["G7"].Value = "Sub-Account";
                worksheet.Cells["H7"].Value = "Sub-Account Type";
                worksheet.Cells["I7"].Value = "Debit";
                worksheet.Cells["J7"].Value = "Credit";
                worksheet.Cells["K7"].Value = "Month to Date";
                worksheet.Cells["L7"].Value = "Running Balance";

                using (var range = worksheet.Cells["A7:L7"])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                var row = 8;
                var currencyFormat = "#,##0.00";
                var totalDebit = 0m;
                var totalCredit = 0m;
                var totalMtd = 0m;
                var finalBalance = 0m;

                foreach (var accountGroup in subsidiaryLedgerByAccountNo
                    .Where(g => !string.IsNullOrEmpty(g.AccountNo))
                    .GroupBy(g => g.AccountNo)
                    .OrderBy(group => group.Key))
                {
                    var accountNo = accountGroup.Key;
                    var account = accountDictionary.GetValueOrDefault(accountNo);
                    var isDebitAccount = account?.NormalBalance == nameof(NormalBalance.Debit);
                    var accountDebit = 0m;
                    var accountCredit = 0m;
                    var accountMtd = 0m;
                    var accountClosingBalance = 0m;

                    var entriesBySubAccount = accountGroup.ToLookup(g => GetSubAccountKey(g.SubAccountType, g.SubAccountId));
                    var beginningBalances = beginningBalancesByAccountNo[accountNo]
                        .GroupBy(b => GetSubAccountKey(b.SubAccountType, b.SubAccountId))
                        .ToDictionary(
                            b => b.Key,
                            b => new { b.First().SubAccountName, NetDebit = b.Sum(x => x.NetDebit) });

                    // Accounts that never used sub-accounts have nothing to break down.
                    if (selectedAccount is null
                        && !entriesBySubAccount.Any(entries => entries.Key.Id.HasValue)
                        && !beginningBalances.Keys.Any(key => key.Id.HasValue))
                    {
                        continue;
                    }

                    // Sub-accounts without movement are still listed when they carry a balance, so totals match the general ledger.
                    var subAccounts = entriesBySubAccount
                        .Select(entries => entries.Key)
                        .Union(beginningBalances.Where(b => b.Value.NetDebit != 0m).Select(b => b.Key))
                        .Where(key => key.Id.HasValue)
                        .Select(key => new
                        {
                            Key = key,
                            Name = entriesBySubAccount[key].MaxBy(g => g.Date)?.SubAccountName
                                   ?? beginningBalances.GetValueOrDefault(key)?.SubAccountName
                        })
                        .OrderBy(subAccount => subAccount.Name);

                    foreach (var subAccount in subAccounts)
                    {
                        var netDebit = beginningBalances.GetValueOrDefault(subAccount.Key)?.NetDebit ?? 0m;
                        var accountBeginningBalance = isDebitAccount ? netDebit : -netDebit;

                        var runningBalance = accountBeginningBalance;

                        // Add beginning balance row for this account
                        worksheet.Cells[row, 4].Value = "Beginning Balance";
                        worksheet.Cells[row, 5].Value = accountNo;
                        worksheet.Cells[row, 6].Value = account?.AccountName;
                        worksheet.Cells[row, 7].Value = subAccount.Name;
                        worksheet.Cells[row, 12].Value = accountBeginningBalance;
                        worksheet.Cells[row, 12].Style.Numberformat.Format = currencyFormat;

                        using (var range = worksheet.Cells[row, 1, row, 12])
                        {
                            range.Style.Font.Italic = true;
                            range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                            range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(242, 242, 242));
                        }

                        row++;

                        var groupDebit = 0m;
                        var groupCredit = 0m;
                        var groupMtd = 0m;

                        foreach (var journal in entriesBySubAccount[subAccount.Key].OrderBy(g => g.Date).ThenBy(g => g.GeneralLedgerBookId))
                        {
                            var transaction = isDebitAccount
                                ? journal.Debit - journal.Credit
                                : journal.Credit - journal.Debit;
                            groupMtd += transaction;
                            runningBalance += transaction;

                            worksheet.Cells[row, 1].Value = journal.Date.ToString("dd-MMM-yyyy");
                            worksheet.Cells[row, 2].Value = journal.ModuleType;
                            worksheet.Cells[row, 3].Value = journal.Reference;
                            worksheet.Cells[row, 4].Value = journal.Description;
                            worksheet.Cells[row, 5].Value = journal.AccountNo;
                            worksheet.Cells[row, 6].Value = journal.AccountTitle;
                            worksheet.Cells[row, 7].Value = subAccountNames.GetValueOrDefault(journal.GeneralLedgerBookId);
                            worksheet.Cells[row, 8].Value = GetSubAccountTypeDisplay(journal, supplierCategories);
                            worksheet.Cells[row, 9].Value = journal.Debit;
                            worksheet.Cells[row, 10].Value = journal.Credit;
                            worksheet.Cells[row, 11].Value = groupMtd;
                            worksheet.Cells[row, 12].Value = runningBalance;

                            worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                            worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;
                            worksheet.Cells[row, 11].Style.Numberformat.Format = currencyFormat;
                            worksheet.Cells[row, 12].Style.Numberformat.Format = currencyFormat;

                            groupDebit += journal.Debit;
                            groupCredit += journal.Credit;

                            row++;
                        }

                        // Subtotal for this account
                        worksheet.Cells[row, 6].Value = "Sub Total:";
                        worksheet.Cells[row, 7].Value = subAccount.Name;
                        worksheet.Cells[row, 9].Value = groupDebit;
                        worksheet.Cells[row, 10].Value = groupCredit;
                        worksheet.Cells[row, 11].Value = groupMtd;
                        worksheet.Cells[row, 12].Value = runningBalance;

                        worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 11].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 12].Style.Numberformat.Format = currencyFormat;

                        using (var range = worksheet.Cells[row, 1, row, 12])
                        {
                            range.Style.Font.Bold = true;
                            range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                            range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                        }

                        accountDebit += groupDebit;
                        accountCredit += groupCredit;
                        accountMtd += groupMtd;
                        accountClosingBalance += runningBalance;

                        row++;
                    }

                    var unassignedKey = GetSubAccountKey(null, null);
                    var unassignedDebit = entriesBySubAccount[unassignedKey].Sum(g => g.Debit);
                    var unassignedCredit = entriesBySubAccount[unassignedKey].Sum(g => g.Credit);
                    var unassignedMtd = isDebitAccount
                        ? unassignedDebit - unassignedCredit
                        : unassignedCredit - unassignedDebit;
                    var unassignedNetDebit = beginningBalances.GetValueOrDefault(unassignedKey)?.NetDebit ?? 0m;
                    var unassignedBalance = (isDebitAccount ? unassignedNetDebit : -unassignedNetDebit) + unassignedMtd;

                    WriteAccountTotalRow(worksheet, row++, accountNo, "Total of Sub-Accounts",
                        accountDebit, accountCredit, accountMtd, accountClosingBalance);
                    WriteAccountTotalRow(worksheet, row++, accountNo, "Entries without Sub-Account (see GL)",
                        unassignedDebit, unassignedCredit, unassignedMtd, unassignedBalance);

                    accountDebit += unassignedDebit;
                    accountCredit += unassignedCredit;
                    accountMtd += unassignedMtd;
                    accountClosingBalance += unassignedBalance;

                    WriteAccountTotalRow(worksheet, row++, accountNo, $"Balance per GL - {account?.AccountName}",
                        accountDebit, accountCredit, accountMtd, accountClosingBalance);

                    totalDebit += accountDebit;
                    totalCredit += accountCredit;
                    totalMtd += accountMtd;
                    finalBalance += accountClosingBalance;
                }

                // Grand total
                using (var range = worksheet.Cells[row, 6, row, 12])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                worksheet.Cells[row, 6].Value = "Grand Total:";
                worksheet.Cells[row, 7].Value = selectedAccount is null
                    ? null
                    : selectedAccount.AccountNumber + " " + selectedAccount.AccountName;
                worksheet.Cells[row, 7].Style.Font.Bold = true;
                worksheet.Cells[row, 9].Value = totalDebit;
                worksheet.Cells[row, 10].Value = totalCredit;
                worksheet.Cells[row, 11].Value = totalMtd;
                worksheet.Cells[row, 12].Value = finalBalance;

                worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 11].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 12].Style.Numberformat.Format = currencyFormat;

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate subsidiary ledger report excel file", "Subsidiary Ledger Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail --

                // Convert the Excel package to a byte array
                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"SubsidiaryLedger_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate subsidiary ledger report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(SubsidiaryLedgerReport));
            }
        }

        #endregion -- Generate Subsidiary Ledger as Excel File

        private async Task<Dictionary<int, string?>> ResolveSubAccountNamesAsync(
            IReadOnlyCollection<FilprideGeneralLedgerBook> generalLedgerBooks,
            CancellationToken cancellationToken)
        {
            var salesDrReferences = generalLedgerBooks
                .Where(gl => gl.ModuleType == nameof(ModuleType.Sales) && gl.Reference.StartsWith("DR"))
                .Select(gl => gl.Reference)
                .Distinct()
                .ToList();

            var deliveryReceipts = salesDrReferences.Count == 0
                ? new Dictionary<string, DeliveryReceiptSubAccountNames>()
                : await _dbContext.FilprideDeliveryReceipts
                    .Where(dr => salesDrReferences.Contains(dr.DeliveryReceiptNo))
                    .Select(dr => new
                    {
                        dr.DeliveryReceiptNo,
                        dr.CustomerOrderSlip!.CustomerName,
                        dr.HaulerName,
                        dr.PurchaseOrder!.SupplierName,
                        dr.CustomerOrderSlip!.CommissioneeName
                    })
                    .ToDictionaryAsync(
                        dr => dr.DeliveryReceiptNo,
                        dr => new DeliveryReceiptSubAccountNames(
                            dr.CustomerName,
                            dr.HaulerName,
                            dr.SupplierName,
                            dr.CommissioneeName),
                        cancellationToken);
            var ledgerReferencesByAccount = generalLedgerBooks
                .GroupBy(gl => gl.AccountNo)
                .ToDictionary(group => group.Key, group => group.ToLookup(gl => gl.Reference));

            return generalLedgerBooks.ToDictionary(
                gl => gl.GeneralLedgerBookId,
                gl => ResolveSubAccountName(gl, ledgerReferencesByAccount[gl.AccountNo], deliveryReceipts));
        }

        private sealed record DeliveryReceiptSubAccountNames(
            string CustomerName,
            string? HaulerName,
            string SupplierName,
            string? CommissioneeName);

        private static string? ResolveSubAccountName(
            FilprideGeneralLedgerBook gl,
            ILookup<string, FilprideGeneralLedgerBook> generalLedgerBooksByReference,
            IReadOnlyDictionary<string, DeliveryReceiptSubAccountNames> deliveryReceipts)
        {
            if (!string.IsNullOrWhiteSpace(gl.SubAccountName))
            {
                return gl.SubAccountName;
            }

            return gl.ModuleType switch
            {
                nameof(ModuleType.Disbursement) => ResolveDisbursementSubAccountName(gl, generalLedgerBooksByReference),
                nameof(ModuleType.Purchase) => FindSubAccountName(generalLedgerBooksByReference, gl.Reference, _apTradeAccount),
                nameof(ModuleType.Sales) => ResolveSalesSubAccountName(gl, generalLedgerBooksByReference, deliveryReceipts),
                nameof(ModuleType.Collection) => FindSubAccountName(generalLedgerBooksByReference, gl.Reference, _arTradeAccount),
                _ => null
            };
        }

        private static string? ResolveDisbursementSubAccountName(
            FilprideGeneralLedgerBook gl,
            ILookup<string, FilprideGeneralLedgerBook> generalLedgerBooksByReference)
        {
            if (gl.Reference.StartsWith("CVN") || gl.Reference.StartsWith("INV"))
            {
                return generalLedgerBooksByReference[gl.Reference]
                    .Where(x =>
                        x.AccountNo == _apNonTradeAccount ||
                        x.AccountNo == _advancesToSupplierAccount ||
                        x.AccountNo == _advancesToEmployeeAccount)
                    .Select(x => x.SubAccountName)
                    .FirstOrDefault();
            }

            return FindSubAccountName(generalLedgerBooksByReference, gl.Reference, _apTradeAccount);
        }

        private static string? FindSubAccountName(
            ILookup<string, FilprideGeneralLedgerBook> generalLedgerBooksByReference,
            string reference,
            string accountNo)
        {
            return generalLedgerBooksByReference[reference]
                .Where(x => x.AccountNo == accountNo)
                .Select(x => x.SubAccountName)
                .FirstOrDefault();
        }

        private static string? ResolveSalesSubAccountName(
            FilprideGeneralLedgerBook gl,
            ILookup<string, FilprideGeneralLedgerBook> generalLedgerBooksByReference,
            IReadOnlyDictionary<string, DeliveryReceiptSubAccountNames> deliveryReceipts)
        {
            if (!gl.Reference.StartsWith("DR"))
            {
                return FindSubAccountName(generalLedgerBooksByReference, gl.Reference, _arTradeAccount);
            }

            if (!deliveryReceipts.TryGetValue(gl.Reference, out var dr))
            {
                return null;
            }

            if (_supplierEntries.Contains(gl.AccountNo))
            {
                return dr.SupplierName;
            }

            if (_haulerEntries.Contains(gl.AccountNo))
            {
                return dr.HaulerName;
            }

            return _commissionEntries.Contains(gl.AccountNo)
                ? dr.CommissioneeName
                : dr.CustomerName;
        }
    }
}
