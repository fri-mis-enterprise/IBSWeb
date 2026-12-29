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
using Microsoft.Extensions.Options;
using OfficeOpenXml.Style;
using OfficeOpenXml;
using Color = System.Drawing.Color;

namespace IBSWeb.Areas.Filpride.Controllers
{
    [Area(nameof(Filpride))]
    [Authorize]
    public class GeneralLedgerReportController : Controller
    {
        private readonly ApplicationDbContext _dbContext;

        private readonly UserManager<ApplicationUser> _userManager;

        private readonly IUnitOfWork _unitOfWork;

        private readonly BrandingOptions _brandingOptions;

        private readonly ILogger<GeneralLedgerReportController> _logger;

        public GeneralLedgerReportController(ApplicationDbContext dbContext, UserManager<ApplicationUser> userManager, IUnitOfWork unitOfWork, ILogger<GeneralLedgerReportController> logger,
            IOptions<BrandingOptions> brandingOptions)
        {
            _dbContext = dbContext;
            _userManager = userManager;
            _unitOfWork = unitOfWork;
            _logger = logger;
            _brandingOptions = brandingOptions.Value;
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

        public IActionResult GeneralLedgerBook()
        {
            return View();
        }

        #region -- Generate GeneralLedgerBook by Transaction as Excel File

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateGeneralLedgerBookExcelFile(ViewModelBook model, CancellationToken cancellationToken)
        {
            var dateFrom = model.DateFrom;
            var dateTo = model.DateTo;
            var extractedBy = GetUserFullName();

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(GeneralLedgerBook));
            }

            try
            {
                var generalBooks = await _unitOfWork.FilprideReport
                .GetGeneralLedgerBooks(model.DateFrom, model.DateTo, cancellationToken);

                if (generalBooks.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(GeneralLedgerBook));
                }
                var supplierCategories = await GetSupplierCategoryLookupAsync(generalBooks, cancellationToken);
                var clearingDates = await _unitOfWork.FilprideReport.GetClearingDatesAsync(generalBooks, cancellationToken);
                var totalDebit = generalBooks.Sum(gb => gb.Debit);
                var totalCredit = generalBooks.Sum(gb => gb.Credit);

                // Create the Excel package
                using var package = new ExcelPackage();
                // Add a new worksheet to the Excel package
                var worksheet = package.Workbook.Worksheets.Add("GeneralLedgerBook");

                // Set the column headers
                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "GENERAL LEDGER";
                mergedCells.Style.Font.Size = 13;
                mergedCells.Style.Font.Bold = true;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date";
                worksheet.Cells["B7"].Value = "Module";
                worksheet.Cells["C7"].Value = "Reference";
                worksheet.Cells["D7"].Value = "Supplier/Customer";
                worksheet.Cells["E7"].Value = "Description";
                worksheet.Cells["F7"].Value = "Account No";
                worksheet.Cells["G7"].Value = "Account Name";
                worksheet.Cells["H7"].Value = "Sub-Account";
                worksheet.Cells["I7"].Value = "Sub-Account Type";
                worksheet.Cells["J7"].Value = "Debit";
                worksheet.Cells["K7"].Value = "Credit";
                worksheet.Cells["L7"].Value = "Posted By";
                worksheet.Cells["M7"].Value = "Clearing Date";

                // Apply styling to the header row
                using (var range = worksheet.Cells["A7:M7"])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                // Populate the data rows
                int row = 8;
                string currencyFormat = "#,##0.00";

                foreach (var gl in generalBooks)
                {
                    worksheet.Cells[row, 1].Value = gl.Date;
                    worksheet.Cells[row, 2].Value = gl.ModuleType;
                    worksheet.Cells[row, 3].Value = gl.Reference;
                    worksheet.Cells[row, 4].Value = gl.CounterpartyName;
                    worksheet.Cells[row, 5].Value = gl.Description;
                    worksheet.Cells[row, 6].Value = gl.AccountNo;
                    worksheet.Cells[row, 7].Value = gl.AccountTitle;
                    worksheet.Cells[row, 8].Value = gl.SubAccountId.HasValue ? gl.SubAccountName : null;
                    worksheet.Cells[row, 9].Value = GetSubAccountTypeDisplay(gl, supplierCategories);
                    worksheet.Cells[row, 10].Value = gl.Debit;
                    worksheet.Cells[row, 11].Value = gl.Credit;
                    worksheet.Cells[row, 12].Value = gl.CreatedBy.ToUpper();
                    worksheet.Cells[row, 13].Value = clearingDates.TryGetValue(gl.Reference, out var clearingDate) ? clearingDate : null;

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 13].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 11].Style.Numberformat.Format = currencyFormat;

                    row++;
                }

                worksheet.Cells[row, 9].Value = "Total ";
                worksheet.Cells[row, 10].Value = totalDebit;
                worksheet.Cells[row, 11].Value = totalCredit;

                worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 11].Style.Numberformat.Format = currencyFormat;

                // Apply style to subtotal row
                using (var range = worksheet.Cells[row, 1, row, 13])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 9, row, 11])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin; // Single top border
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double; // Double bottom border
                }

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate general ledger by transaction report excel file", "General Ledger Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail --

                // Convert the Excel package to a byte array
                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"GeneralLedgerBook_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate general ledger by transaction excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(GeneralLedgerBook));
            }
        }

        #endregion -- Generate GeneralLedgerBook by Transaction as Excel File

        public async Task<IActionResult> GeneralLedgerReportByAccountNumber()
        {
            var viewModel = new GeneralLedgerReportViewModel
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

        #region -- Generate General Ledger by Account Number as Excel File

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateGeneralLedgerReportByAccountNumberExcelFile(GeneralLedgerReportViewModel model, CancellationToken cancellationToken)
        {
            var dateFrom = model.DateFrom;
            var dateTo = model.DateTo;

            try
            {
                var selectedAccountNo = model.AccountNo?
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault();

                var selectedAccount = await _unitOfWork.FilprideChartOfAccount
                    .GetAsyncIgnoreQueryFilters(coa => selectedAccountNo != null && coa.AccountNumber == selectedAccountNo, cancellationToken);

                var generalLedgerByAccountNo = await _dbContext.FilprideGeneralLedgerBooks
                    .Where(g =>
                        g.Date >= dateFrom && g.Date <= dateTo &&
                        (selectedAccount == null || g.AccountNo == selectedAccount.AccountNumber) &&
                        true)
                    .ToListAsync(cancellationToken);

                if (generalLedgerByAccountNo.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(GeneralLedgerReportByAccountNumber));
                }

                var supplierCategories = await GetSupplierCategoryLookupAsync(generalLedgerByAccountNo, cancellationToken);
                var clearingDates = await _unitOfWork.FilprideReport.GetClearingDatesAsync(generalLedgerByAccountNo, cancellationToken);
                var accountNumbers = generalLedgerByAccountNo
                    .Select(g => g.AccountNo)
                    .Where(a => !string.IsNullOrEmpty(a))
                    .Distinct()
                    .ToList();

                var accounts = await _unitOfWork.FilprideChartOfAccount
                    .GetAllAsyncIgnoreQueryFilters(a => accountNumbers.Contains(a.AccountNumber!), cancellationToken);

                var accountDictionary = accounts
                    .Where(a => !string.IsNullOrEmpty(a.AccountNumber))
                    .ToDictionary(a => a.AccountNumber!, a => a);

                var beginningBalanceDictionary = await _unitOfWork.FilprideReport
                    .GetBalanceSheetAccountBalancesAsync(dateFrom.AddDays(-1), cancellationToken);

                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("GeneralLedger");

                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "GENERAL LEDGER BY ACCOUNT NUMBER";
                mergedCells.Style.Font.Size = 13;
                mergedCells.Style.Font.Bold = true;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Account No:";
                worksheet.Cells["A4"].Value = "Account Name:";
                worksheet.Cells["A5"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom:yyyy-MM-dd} - {dateTo:yyyy-MM-dd}";
                worksheet.Cells["B3"].Value = $"{selectedAccount?.AccountNumber}";
                worksheet.Cells["B4"].Value = $"{selectedAccount?.AccountName}";
                worksheet.Cells["B5"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date";
                worksheet.Cells["B7"].Value = "Module";
                worksheet.Cells["C7"].Value = "Reference";
                worksheet.Cells["D7"].Value = "Supplier/Customer";
                worksheet.Cells["E7"].Value = "Particular";
                worksheet.Cells["F7"].Value = "Account No";
                worksheet.Cells["G7"].Value = "Account Name";
                worksheet.Cells["H7"].Value = "Sub-Account";
                worksheet.Cells["I7"].Value = "Sub-Account Type";
                worksheet.Cells["J7"].Value = "Debit";
                worksheet.Cells["K7"].Value = "Credit";
                worksheet.Cells["L7"].Value = "Month to Date";
                worksheet.Cells["M7"].Value = "Running Balance";
                worksheet.Cells["N7"].Value = "Clearing Date";

                using (var range = worksheet.Cells["A7:N7"])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                int row = 8;
                string currencyFormat = "#,##0.00";
                decimal totalDebit = 0;
                decimal totalCredit = 0;
                decimal totalMtd = 0;
                decimal finalBalance = 0;

                var accountBalances = new Dictionary<string, decimal>();

                foreach (var grouped in generalLedgerByAccountNo
                    .Where(g => !string.IsNullOrEmpty(g.AccountNo))
                    .OrderBy(g => g.AccountNo)
                    .GroupBy(g => g.AccountNo))
                {
                    var accountNo = grouped.Key;

                    var accountBeginningBalance = beginningBalanceDictionary.GetValueOrDefault(accountNo, 0m);

                    // Initialize running balance for this account
                    accountBalances[accountNo] = accountBeginningBalance;

                    // Get account details from dictionary
                    var account = accountDictionary.TryGetValue(accountNo, out var value)
                        ? value
                        : null;

                    var isDebitAccount = account?.NormalBalance == nameof(NormalBalance.Debit);

                    // Add beginning balance row for this account
                    worksheet.Cells[row, 5].Value = "Beginning Balance";
                    worksheet.Cells[row, 6].Value = accountNo;
                    worksheet.Cells[row, 7].Value = account?.AccountName;
                    worksheet.Cells[row, 13].Value = accountBeginningBalance;
                    worksheet.Cells[row, 13].Style.Numberformat.Format = currencyFormat;

                    using (var range = worksheet.Cells[row, 1, row, 14])
                    {
                        range.Style.Font.Italic = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(242, 242, 242));
                    }

                    row++;

                    decimal groupDebit = 0;
                    decimal groupCredit = 0;
                    decimal groupMtd = 0;

                    foreach (var journal in grouped.OrderBy(g => g.Date))
                    {
                        decimal transaction;

                        if (isDebitAccount)
                        {
                            transaction = journal.Debit - journal.Credit;
                            groupMtd += transaction;
                            accountBalances[accountNo] += transaction;
                        }
                        else
                        {
                            transaction = journal.Credit - journal.Debit;
                            groupMtd += transaction;
                            accountBalances[accountNo] += transaction;
                        }

                        worksheet.Cells[row, 1].Value = journal.Date.ToString("dd-MMM-yyyy");
                        worksheet.Cells[row, 2].Value = journal.ModuleType;
                        worksheet.Cells[row, 3].Value = journal.Reference;
                        worksheet.Cells[row, 4].Value = journal.CounterpartyName;
                        worksheet.Cells[row, 5].Value = journal.Description;
                        worksheet.Cells[row, 6].Value = journal.AccountNo;
                        worksheet.Cells[row, 7].Value = journal.AccountTitle;
                        worksheet.Cells[row, 8].Value = journal.SubAccountId.HasValue ? journal.SubAccountName : null;
                        worksheet.Cells[row, 9].Value = GetSubAccountTypeDisplay(journal, supplierCategories);
                        worksheet.Cells[row, 10].Value = journal.Debit;
                        worksheet.Cells[row, 11].Value = journal.Credit;
                        worksheet.Cells[row, 12].Value = groupMtd;
                        worksheet.Cells[row, 13].Value = accountBalances[accountNo];
                        worksheet.Cells[row, 14].Value = clearingDates.TryGetValue(journal.Reference, out var clearingDate)
                            ? clearingDate.ToString("dd-MMM-yyyy")
                            : null;

                        worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 11].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 12].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 13].Style.Numberformat.Format = currencyFormat;

                        groupDebit += journal.Debit;
                        groupCredit += journal.Credit;

                        row++;
                    }

                    // Subtotal for this account
                    worksheet.Cells[row, 9].Value = "Total " + account?.AccountName;
                    worksheet.Cells[row, 10].Value = groupDebit;
                    worksheet.Cells[row, 11].Value = groupCredit;
                    worksheet.Cells[row, 12].Value = groupMtd;
                    worksheet.Cells[row, 13].Value = accountBalances[accountNo];

                    worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 11].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 12].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 13].Style.Numberformat.Format = currencyFormat;

                    using (var range = worksheet.Cells[row, 1, row, 14])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                    }

                    totalDebit += groupDebit;
                    totalCredit += groupCredit;
                    totalMtd += groupMtd;
                    finalBalance += accountBalances[accountNo];

                    row++;
                }

                // Grand total
                using (var range = worksheet.Cells[row, 9, row, 13])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                worksheet.Cells[row, 9].Value = "Total";
                worksheet.Cells[row, 9].Style.Font.Bold = true;
                worksheet.Cells[row, 10].Value = totalDebit;
                worksheet.Cells[row, 11].Value = totalCredit;
                worksheet.Cells[row, 12].Value = totalMtd;
                worksheet.Cells[row, 13].Value = finalBalance;

                worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 11].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 12].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 13].Style.Numberformat.Format = currencyFormat;

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate general ledger by account number report excel file", "General Ledger Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail --

                // Convert the Excel package to a byte array
                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"GeneralLedgerByAccountNo_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate general ledger by account number report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(GeneralLedgerReportByAccountNumber));
            }
        }

        #endregion -- Generate General Ledger by Account Number as Excel File

        #region -- Generate General Ledger Journal Voucher Report for Selling Price Updates as Excel File

        [HttpGet]
        public IActionResult JournalVoucherSellingPriceReport()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JournalVoucherSellingPriceReportExcel(ViewModelBook model, CancellationToken cancellationToken)
        {
            var dateFrom = model.DateFrom;
            var dateTo = model.DateTo;
            var extractedBy = GetUserFullName();

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(JournalVoucherSellingPriceReport));
            }

            if (model.DateFrom > model.DateTo)
            {
                TempData["warning"] = "Date From cannot be greater than Date To.";
                return RedirectToAction(nameof(JournalVoucherSellingPriceReport));
            }

            try
            {
                var generalBooks = await _unitOfWork.FilprideReport
                    .GetGeneralLedgerBooks(model.DateFrom, model.DateTo, cancellationToken);

                var filteredData = generalBooks
                    .Where(gb => gb.Description.Contains("update price", StringComparison.CurrentCultureIgnoreCase))
                    .ToList();

                if (filteredData.Count == 0)
                {
                    TempData["info"] = "No records found for updating selling price in the selected date range.";
                    return RedirectToAction(nameof(JournalVoucherSellingPriceReport));
                }

                var totalDebit = filteredData.Sum(gb => gb.Debit);
                var totalCredit = filteredData.Sum(gb => gb.Credit);

                using var package = new ExcelPackage();

                var worksheet = package.Workbook.Worksheets.Add("JV Selling Price Updates");

                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "JOURNAL VOUCHER REPORT FOR SELLING PRICE UPDATES";
                mergedCells.Style.Font.Size = 13;
                mergedCells.Style.Font.Bold = true;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date";
                worksheet.Cells["B7"].Value = "Reference";
                worksheet.Cells["C7"].Value = "Supplier/Customer";
                worksheet.Cells["D7"].Value = "Description";
                worksheet.Cells["E7"].Value = "Account No";
                worksheet.Cells["F7"].Value = "Account Name";
                worksheet.Cells["G7"].Value = "Sub-Account";
                worksheet.Cells["H7"].Value = "Debit";
                worksheet.Cells["I7"].Value = "Credit";
                worksheet.Cells["J7"].Value = "Posted By";

                using (var range = worksheet.Cells["A7:J7"])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                int row = 8;
                string currencyFormat = "#,##0.00";

                foreach (var gl in filteredData)
                {
                    worksheet.Cells[row, 1].Value = gl.Date;
                    worksheet.Cells[row, 2].Value = gl.Reference;
                    worksheet.Cells[row, 3].Value = gl.CounterpartyName;
                    worksheet.Cells[row, 4].Value = gl.Description;
                    worksheet.Cells[row, 5].Value = gl.AccountNo;
                    worksheet.Cells[row, 6].Value = gl.AccountTitle;
                    worksheet.Cells[row, 7].Value = gl.SubAccountId.HasValue ? gl.SubAccountName : null;
                    worksheet.Cells[row, 8].Value = gl.Debit;
                    worksheet.Cells[row, 9].Value = gl.Credit;
                    worksheet.Cells[row, 10].Value = gl.CreatedBy.ToUpper();

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;

                    row++;
                }

                worksheet.Cells[row, 7].Value = "Total ";
                worksheet.Cells[row, 8].Value = totalDebit;
                worksheet.Cells[row, 9].Value = totalCredit;

                worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;

                using (var range = worksheet.Cells[row, 1, row, 10])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 7, row, 9])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail

                FilprideAuditTrail auditTrailBook = new(
                    GetUserFullName(),
                    "Generate general ledger journal voucher - updating selling price report excel file",
                    "General Ledger JV Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes,
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"JV_UpdatingSellingPrice_{dateFrom:yyyyMMdd}_{dateTo:yyyyMMdd}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate JV updating selling price report excel. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(JournalVoucherSellingPriceReport));
            }
        }

        #endregion -- Generate General Ledger Journal Voucher Report for Selling Price Updates as Excel File

        #region -- Generate General Ledger Journal Voucher Report for Unit Cost Updates as Excel File

        [HttpGet]
        public IActionResult JournalVoucherUnitCostReport()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JournalVoucherUnitCostReportExcel(ViewModelBook model, CancellationToken cancellationToken)
        {
            var dateFrom = model.DateFrom;
            var dateTo = model.DateTo;
            var extractedBy = GetUserFullName();

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(JournalVoucherUnitCostReport));
            }

            if (model.DateFrom > model.DateTo)
            {
                TempData["warning"] = "Date From cannot be greater than Date To.";
                return RedirectToAction(nameof(JournalVoucherUnitCostReport));
            }

            try
            {
                var generalBooks = await _unitOfWork.FilprideReport
                    .GetGeneralLedgerBooks(model.DateFrom, model.DateTo, cancellationToken);

                var filteredData = generalBooks
                    .Where(gb => gb.Description.Contains("update cost", StringComparison.CurrentCultureIgnoreCase))
                    .ToList();

                if (filteredData.Count == 0)
                {
                    TempData["info"] = "No records found for updating unit cost in the selected date range.";
                    return RedirectToAction(nameof(JournalVoucherUnitCostReport));
                }

                var totalDebit = filteredData.Sum(gb => gb.Debit);
                var totalCredit = filteredData.Sum(gb => gb.Credit);

                using var package = new ExcelPackage();

                var worksheet = package.Workbook.Worksheets.Add("JV Unit Cost Updates");

                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "JOURNAL VOUCHER REPORT FOR UNIT COST UPDATES";
                mergedCells.Style.Font.Size = 13;
                mergedCells.Style.Font.Bold = true;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date";
                worksheet.Cells["B7"].Value = "Reference";
                worksheet.Cells["C7"].Value = "Supplier/Customer";
                worksheet.Cells["D7"].Value = "Description";
                worksheet.Cells["E7"].Value = "Account No";
                worksheet.Cells["F7"].Value = "Account Name";
                worksheet.Cells["G7"].Value = "Sub-Account";
                worksheet.Cells["H7"].Value = "Debit";
                worksheet.Cells["I7"].Value = "Credit";
                worksheet.Cells["J7"].Value = "Posted By";

                using (var range = worksheet.Cells["A7:J7"])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                int row = 8;
                string currencyFormat = "#,##0.00";

                foreach (var gl in filteredData)
                {
                    worksheet.Cells[row, 1].Value = gl.Date;
                    worksheet.Cells[row, 2].Value = gl.Reference;
                    worksheet.Cells[row, 3].Value = gl.CounterpartyName;
                    worksheet.Cells[row, 4].Value = gl.Description;
                    worksheet.Cells[row, 5].Value = gl.AccountNo;
                    worksheet.Cells[row, 6].Value = gl.AccountTitle;
                    worksheet.Cells[row, 7].Value = gl.SubAccountId.HasValue ? gl.SubAccountName : null;
                    worksheet.Cells[row, 8].Value = gl.Debit;
                    worksheet.Cells[row, 9].Value = gl.Credit;
                    worksheet.Cells[row, 10].Value = gl.CreatedBy.ToUpper();

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;

                    row++;
                }

                worksheet.Cells[row, 7].Value = "Total ";
                worksheet.Cells[row, 8].Value = totalDebit;
                worksheet.Cells[row, 9].Value = totalCredit;

                worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;

                using (var range = worksheet.Cells[row, 1, row, 10])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 7, row, 9])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail

                FilprideAuditTrail auditTrailBook = new(
                    GetUserFullName(),
                    "Generate general ledger journal voucher - updating unit cost report excel file",
                    "General Ledger JV Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes,
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"JV_UpdatingUnitCost_{dateFrom:yyyyMMdd}_{dateTo:yyyyMMdd}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate JV updating unit cost report excel. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(JournalVoucherUnitCostReport));
            }
        }

        #endregion -- Generate General Ledger Journal Voucher Report for Unit Cost Updates as Excel File

        #region -- Generate General Ledger Journal Voucher Report for Commission Updates as Excel File

        [HttpGet]
        public IActionResult JournalVoucherCommissionReport()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JournalVoucherCommissionReportExcel(ViewModelBook model, CancellationToken cancellationToken)
        {
            var dateFrom = model.DateFrom;
            var dateTo = model.DateTo;
            var extractedBy = GetUserFullName();

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(JournalVoucherCommissionReport));
            }

            if (model.DateFrom > model.DateTo)
            {
                TempData["warning"] = "Date From cannot be greater than Date To.";
                return RedirectToAction(nameof(JournalVoucherCommissionReport));
            }

            try
            {
                var generalBooks = await _unitOfWork.FilprideReport
                    .GetGeneralLedgerBooks(model.DateFrom, model.DateTo, cancellationToken);

                var filteredData = generalBooks
                    .Where(gb =>
                        gb.Description.Contains("update commission", StringComparison.CurrentCultureIgnoreCase) ||
                        gb.Description.Contains("cost of money", StringComparison.CurrentCultureIgnoreCase))
                    .ToList();

                if (filteredData.Count == 0)
                {
                    TempData["info"] = "No records found for updating commission in the selected date range.";
                    return RedirectToAction(nameof(JournalVoucherCommissionReport));
                }

                var totalDebit = filteredData.Sum(gb => gb.Debit);
                var totalCredit = filteredData.Sum(gb => gb.Credit);

                using var package = new ExcelPackage();

                var worksheet = package.Workbook.Worksheets.Add("JV Commission Updates");

                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "JOURNAL VOUCHER REPORT FOR COMMISSION UPDATES";
                mergedCells.Style.Font.Size = 13;
                mergedCells.Style.Font.Bold = true;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date";
                worksheet.Cells["B7"].Value = "Reference";
                worksheet.Cells["C7"].Value = "Supplier/Customer";
                worksheet.Cells["D7"].Value = "Description";
                worksheet.Cells["E7"].Value = "Account No";
                worksheet.Cells["F7"].Value = "Account Name";
                worksheet.Cells["G7"].Value = "Sub-Account";
                worksheet.Cells["H7"].Value = "Debit";
                worksheet.Cells["I7"].Value = "Credit";
                worksheet.Cells["J7"].Value = "Posted By";

                using (var range = worksheet.Cells["A7:J7"])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                int row = 8;
                string currencyFormat = "#,##0.00";

                foreach (var gl in filteredData)
                {
                    worksheet.Cells[row, 1].Value = gl.Date;
                    worksheet.Cells[row, 2].Value = gl.Reference;
                    worksheet.Cells[row, 3].Value = gl.CounterpartyName;
                    worksheet.Cells[row, 4].Value = gl.Description;
                    worksheet.Cells[row, 5].Value = gl.AccountNo;
                    worksheet.Cells[row, 6].Value = gl.AccountTitle;
                    worksheet.Cells[row, 7].Value = gl.SubAccountId.HasValue ? gl.SubAccountName : null;
                    worksheet.Cells[row, 8].Value = gl.Debit;
                    worksheet.Cells[row, 9].Value = gl.Credit;
                    worksheet.Cells[row, 10].Value = gl.CreatedBy.ToUpper();

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;

                    row++;
                }

                worksheet.Cells[row, 7].Value = "Total ";
                worksheet.Cells[row, 8].Value = totalDebit;
                worksheet.Cells[row, 9].Value = totalCredit;

                worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;

                using (var range = worksheet.Cells[row, 1, row, 10])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 7, row, 9])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail

                FilprideAuditTrail auditTrailBook = new(
                    GetUserFullName(),
                    "Generate general ledger journal voucher - updating commission report excel file",
                    "General Ledger JV Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes,
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"JV_UpdatingCommission_{dateFrom:yyyyMMdd}_{dateTo:yyyyMMdd}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate JV updating commission report excel. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(JournalVoucherCommissionReport));
            }
        }

        #endregion -- Generate General Ledger Journal Voucher Report for Commission Updates as Excel File

        #region -- Generate General Ledger Journal Voucher Report for Freight Updates as Excel File

        [HttpGet]
        public IActionResult JournalVoucherFreightReport()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JournalVoucherFreightReportExcel(ViewModelBook model, CancellationToken cancellationToken)
        {
            var dateFrom = model.DateFrom;
            var dateTo = model.DateTo;
            var extractedBy = GetUserFullName();

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(JournalVoucherFreightReport));
            }

            if (model.DateFrom > model.DateTo)
            {
                TempData["warning"] = "Date From cannot be greater than Date To.";
                return RedirectToAction(nameof(JournalVoucherFreightReport));
            }

            try
            {
                var generalBooks = await _unitOfWork.FilprideReport
                    .GetGeneralLedgerBooks(model.DateFrom, model.DateTo, cancellationToken);

                var filteredData = generalBooks
                    .Where(gb => gb.Description.Contains("update freight", StringComparison.CurrentCultureIgnoreCase))
                    .ToList();

                if (filteredData.Count == 0)
                {
                    TempData["info"] = "No records found for updating freight in the selected date range.";
                    return RedirectToAction(nameof(JournalVoucherFreightReport));
                }

                var totalDebit = filteredData.Sum(gb => gb.Debit);
                var totalCredit = filteredData.Sum(gb => gb.Credit);

                using var package = new ExcelPackage();

                var worksheet = package.Workbook.Worksheets.Add("JV Freight Updates");

                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "JOURNAL VOUCHER REPORT FOR FREIGHT UPDATES";
                mergedCells.Style.Font.Size = 13;
                mergedCells.Style.Font.Bold = true;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date";
                worksheet.Cells["B7"].Value = "Reference";
                worksheet.Cells["C7"].Value = "Supplier/Customer";
                worksheet.Cells["D7"].Value = "Description";
                worksheet.Cells["E7"].Value = "Account No";
                worksheet.Cells["F7"].Value = "Account Name";
                worksheet.Cells["G7"].Value = "Sub-Account";
                worksheet.Cells["H7"].Value = "Debit";
                worksheet.Cells["I7"].Value = "Credit";
                worksheet.Cells["J7"].Value = "Posted By";

                using (var range = worksheet.Cells["A7:J7"])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                int row = 8;
                string currencyFormat = "#,##0.00";

                foreach (var gl in filteredData)
                {
                    worksheet.Cells[row, 1].Value = gl.Date;
                    worksheet.Cells[row, 2].Value = gl.Reference;
                    worksheet.Cells[row, 3].Value = gl.CounterpartyName;
                    worksheet.Cells[row, 4].Value = gl.Description;
                    worksheet.Cells[row, 5].Value = gl.AccountNo;
                    worksheet.Cells[row, 6].Value = gl.AccountTitle;
                    worksheet.Cells[row, 7].Value = gl.SubAccountId.HasValue ? gl.SubAccountName : null;
                    worksheet.Cells[row, 8].Value = gl.Debit;
                    worksheet.Cells[row, 9].Value = gl.Credit;
                    worksheet.Cells[row, 10].Value = gl.CreatedBy.ToUpper();

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;

                    row++;
                }

                worksheet.Cells[row, 7].Value = "Total ";
                worksheet.Cells[row, 8].Value = totalDebit;
                worksheet.Cells[row, 9].Value = totalCredit;

                worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;

                using (var range = worksheet.Cells[row, 1, row, 10])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 7, row, 9])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail

                FilprideAuditTrail auditTrailBook = new(
                    GetUserFullName(),
                    "Generate general ledger journal voucher - updating freight report excel file",
                    "General Ledger JV Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes,
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"JV_UpdatingFreight_{dateFrom:yyyyMMdd}_{dateTo:yyyyMMdd}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate JV updating freight report excel. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(JournalVoucherFreightReport));
            }
        }

        #endregion -- Generate General Ledger Journal Voucher Report for Freight Updates as Excel File

    }
}
