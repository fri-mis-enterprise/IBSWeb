using System.Security.Claims;
using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models.Enums;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.MasterFile;
using IBS.Models.Filpride.ViewModels;
using IBS.Models;
using IBS.Utility.Constants;
using IBS.Utility.Helpers;
using IBS.Utility;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OfficeOpenXml.Style;
using OfficeOpenXml;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace IBSWeb.Areas.Filpride.Controllers
{
    [Area(nameof(Filpride))]
    [Authorize]
    public class FinancialReportController : Controller
    {
        private readonly ApplicationDbContext _dbContext;

        private readonly UserManager<ApplicationUser> _userManager;

        private readonly string _documentLogoPath;

        private readonly BrandingOptions _brandingOptions;

        private readonly IUnitOfWork _unitOfWork;

        private readonly ILogger<FinancialReportController> _logger;

        public FinancialReportController(ApplicationDbContext dbContext,
            UserManager<ApplicationUser> userManager,
            IWebHostEnvironment webHostEnvironment, IUnitOfWork unitOfWork,
            ILogger<FinancialReportController> logger,
            IOptions<BrandingOptions> brandingOptions)
        {
            _dbContext = dbContext;
            _userManager = userManager;
            _unitOfWork = unitOfWork;
            _logger = logger;
            _brandingOptions = brandingOptions.Value;
            _documentLogoPath = Path.Combine(webHostEnvironment.WebRootPath, _brandingOptions.DocumentLogoPath.TrimStart('/', '\\'));
        }

        private string GetUserFullName()
        {
            return User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value
                   ?? User.Identity?.Name!;
        }

        // Contra accounts (normal balance opposite the parent's) reduce the parent's total.
        // Comparing with any ancestor matches applying this level by level, since NormalBalance has only two values.
        private static decimal NetToParent(FilprideChartOfAccount account, FilprideChartOfAccount parent, decimal balance)
        {
            return account.NormalBalance == parent.NormalBalance ? balance : -balance;
        }

        private static void AddCloseNote(ExcelRange range, string note)
        {
            range.Merge = true;
            range.Value = note;
            range.Style.Font.Italic = true;
            range.Style.WrapText = true;
            range.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
            range.Worksheet.Row(range.Start.Row).Height = 34;
        }

        [HttpGet]
        public IActionResult ProfitAndLossReport()
        {
            return View();
        }

        #region -- Generated Profit and Loss Report as Quest PDF

        public async Task<IActionResult> GenerateProfitAndLossReport(DateOnly monthDate, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(ProfitAndLossReport));
            }

            try
            {
                if (monthDate == default)
                {
                    return BadRequest();
                }

                var firstDayOfMonth = new DateOnly(monthDate.Year, monthDate.Month, 1);
                var lastDayOfMonth = firstDayOfMonth.AddMonths(1).AddDays(-1);

                var generalLedgers = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Include(gl => gl.Account)
                    .Where(gl =>
                        gl.Date >= firstDayOfMonth &&
                        gl.Date <= lastDayOfMonth)
                    .ToListAsync(cancellationToken);

                var chartOfAccounts = await _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .Include(coa => coa.Children)
                    .OrderBy(coa => coa.AccountNumber)
                    .Where(coa => coa.FinancialStatementType == nameof(FinancialStatementType.PnL))
                    .ToListAsync(cancellationToken);

                var nibitForThePeriod = await _dbContext.FilprideMonthlyNibits
                    .FirstOrDefaultAsync(m => m.Year == monthDate.Year &&
                                              m.Month == monthDate.Month, cancellationToken);

                if (nibitForThePeriod == null)
                {
                    TempData["info"] = "NIBIT For The Period not found. Contact MIS-Enterprise.";
                    return RedirectToAction(nameof(ProfitAndLossReport));
                }

                if (!generalLedgers.Any())
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(ProfitAndLossReport));
                }

                var document = Document.Create(container =>
                {
                    container.Page(page =>
                    {
                        #region -- Page Setup

                            page.Size(PageSizes.Letter.Portrait());
                            page.Margin(20);
                            page.DefaultTextStyle(x => x.FontSize(10).FontFamily("Lato"));

                        #endregion

                        #region -- Header

                            var imgFilprideLogoPath = _documentLogoPath;

                            page.Header().Height(140).Column(column =>
                            {
                                column.Item().Text(_brandingOptions.LegalName).FontSize(16).SemiBold().AlignCenter();

                                column.Item().AlignCenter().Row(row =>
                                {
                                    row.Spacing(10);
                                    row.ConstantItem(150).Height(45)
                                        .Image(QuestPDF.Infrastructure.Image.FromFile(imgFilprideLogoPath)).FitHeight().FitWidth();
                                    row.Spacing(10);
                                });

                                column.Item().Text("PNL REPORT").FontSize(14).SemiBold().AlignCenter();
                                column.Item().Text($"As Of {monthDate:MMM yyyy}").SemiBold().AlignCenter();
                            });

                        #endregion

                        #region -- Content

                        page.Content().PaddingTop(10).Table(table =>
                        {
                            #region -- Columns Definition

                                table.ColumnsDefinition(columns =>
                                {
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.RelativeColumn();
                                    columns.ConstantColumn(100);
                                });

                            #endregion

                            #region -- Table Header

                                table.Header(header =>
                                {
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L1").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L2").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L3").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L4").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).BorderTop(0.5f).BorderLeft(0.5f).BorderBottom(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L5").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).BorderTop(0.5f).BorderRight(0.5f);
                                });

                            #endregion

                            #region -- Loop to Show Records

                            decimal totalRevenue = 0;
                            foreach (var record in chartOfAccounts.Where(a => a.IsMain).OrderBy(a => a.AccountNumber))
                            {
                                decimal grandTotal = 0;

                                table.Cell().ColumnSpan(6).Border(0.5f).Padding(3).Text(record.AccountName);

                                foreach (var levelTwo in record.Children.OrderBy(l => l.AccountNumber))
                                {
                                    decimal subTotal = 0;
                                    table.Cell().BorderLeft(0.5f).BorderBottom(0.5f);
                                    table.Cell().ColumnSpan(5).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelTwo.AccountName);

                                    foreach (var levelThree in levelTwo.Children.OrderBy(l => l.AccountNumber))
                                    {
                                        table.Cell().ColumnSpan(2).BorderLeft(0.5f).BorderBottom(0.5f);
                                        table.Cell().ColumnSpan(4).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelThree.AccountName);

                                        foreach (var levelFour in levelThree.Children.OrderBy(l => l.AccountNumber))
                                        {
                                            table.Cell().ColumnSpan(3).BorderLeft(0.5f).BorderBottom(0.5f);
                                            table.Cell().ColumnSpan(2).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelFour.AccountName);
                                            var levelFourBalance = generalLedgers
                                                .Where(gl => gl.AccountNo == levelFour.AccountNumber)
                                                .Sum(gl => gl.Account.NormalBalance == nameof(NormalBalance.Debit)
                                                    ? gl.Debit - gl.Credit
                                                    : gl.Credit - gl.Debit);
                                            table.Cell().Border(0.5f).Padding(3).AlignRight().Text(levelFourBalance != 0 ? levelFourBalance < 0 ? $"({Math.Abs(levelFourBalance).ToString(SD.Two_Decimal_Format)})" : levelFourBalance.ToString(SD.Two_Decimal_Format) : null).FontColor(levelFourBalance < 0 ? Colors.Red.Medium : Colors.Black);
                                            subTotal += NetToParent(levelFour, levelTwo, levelFourBalance);

                                            foreach (var levelFive in levelFour.Children.OrderBy(l => l.AccountNumber))
                                            {
                                                table.Cell().ColumnSpan(4).BorderLeft(0.5f).BorderBottom(0.5f);
                                                table.Cell().BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelFive.AccountName);
                                                var levelFiveBalance = generalLedgers
                                                    .Where(gl => gl.AccountNo == levelFive.AccountNumber)
                                                    .Sum(gl => gl.Account.NormalBalance == nameof(NormalBalance.Debit)
                                                        ? gl.Debit - gl.Credit
                                                        : gl.Credit - gl.Debit);
                                                table.Cell().Border(0.5f).Padding(3).AlignRight().Text(levelFiveBalance != 0 ? levelFiveBalance < 0 ? $"({Math.Abs(levelFiveBalance).ToString(SD.Two_Decimal_Format)})" : levelFiveBalance.ToString(SD.Two_Decimal_Format) : null).FontColor(levelFiveBalance < 0 ? Colors.Red.Medium : Colors.Black);
                                                subTotal += NetToParent(levelFive, levelTwo, levelFiveBalance);
                                            }
                                        }
                                    }

                                    table.Cell().BorderLeft(0.5f).BorderBottom(0.5f);
                                    table.Cell().ColumnSpan(4).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text($"TOTAL {levelTwo.AccountName.ToUpper()}").SemiBold();

                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(subTotal != 0 ? subTotal < 0 ? $"({Math.Abs(subTotal).ToString(SD.Two_Decimal_Format)})" : subTotal.ToString(SD.Two_Decimal_Format) : null).FontColor(subTotal < 0 ? Colors.Red.Medium : Colors.Black).SemiBold();
                                    grandTotal += NetToParent(levelTwo, record, subTotal);

                                }

                                table.Cell().ColumnSpan(5).Border(0.5f).Padding(3).Text($"TOTAL {record.AccountName.ToUpper()}").Bold();

                                table.Cell().Border(0.5f).Padding(3).AlignRight().Text(grandTotal != 0 ? grandTotal < 0 ? $"({Math.Abs(grandTotal).ToString(SD.Two_Decimal_Format)})" : grandTotal.ToString(SD.Two_Decimal_Format) : null).Bold();

                                if (record.AccountName.Contains("Revenue"))
                                {
                                    totalRevenue = grandTotal;
                                }

                                if (record.AccountName.Contains("Cost of Goods Sold"))
                                {
                                    var totalGrossMargin = totalRevenue - grandTotal;

                                    table.Cell().ColumnSpan(5).Border(0.5f).Padding(3).Text("TOTAL GROSS MARGIN").Bold();

                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(totalGrossMargin != 0 ? totalGrossMargin < 0 ? $"({Math.Abs(totalGrossMargin).ToString(SD.Two_Decimal_Format)})" : totalGrossMargin.ToString(SD.Two_Decimal_Format) : null).Bold();
                                }

                            }

                            table.Cell().ColumnSpan(6).Border(0.5f).Text("");
                            table.Cell().ColumnSpan(5).Border(0.5f).Padding(3).Text("NIBIT").Bold();
                            table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.NetIncome != 0 ? nibitForThePeriod.NetIncome < 0 ? $"({Math.Abs(nibitForThePeriod.NetIncome).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.NetIncome.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.NetIncome < 0 ? Colors.Red.Medium : Colors.Black).Bold();

                            #endregion

                        });

                        #endregion

                        #region -- Footer

                        page.Footer().AlignRight().Text(x =>
                        {
                            x.Span("Page ");
                            x.CurrentPageNumber();
                            x.Span(" of ");
                            x.TotalPages();
                        });

                        #endregion
                    });
                });

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate profit and loss report quest pdf", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var pdfBytes = document.GeneratePdf();
                return File(pdfBytes, "application/pdf");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate profit and loss report quest pdf. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(ProfitAndLossReport));
            }
        }

        #endregion

        #region -- Generate PNL Report as Excel File --
        [HttpPost]

        public async Task<IActionResult> ProfitAndLossReport(DateOnly monthDate, CancellationToken cancellationToken)
        {
            try
            {
                if (monthDate == default)
                {
                    return BadRequest();
                }

                var firstDayOfMonth = new DateOnly(monthDate.Year, monthDate.Month, 1);
                var lastDayOfMonth = firstDayOfMonth.AddMonths(1).AddDays(-1);
                var firstDayOfYear = new DateOnly(monthDate.Year, 1, 1);

                var generalLedgers = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Include(gl => gl.Account) // Level 4
                    .Where(gl =>
                        gl.Date >= firstDayOfYear &&
                        gl.Date <= lastDayOfMonth)
                    .ToListAsync(cancellationToken);

                var monthToDateGeneralLedgers = generalLedgers
                    .Where(gl => gl.Date >= firstDayOfMonth)
                    .ToList();

                var chartOfAccounts = await _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .Include(coa => coa.Children)
                    .Where(coa => coa.FinancialStatementType == nameof(FinancialStatementType.PnL))
                    .OrderBy(coa => coa.AccountNumber)
                    .ToListAsync(cancellationToken);

                var nibitsForYearToDate = await _dbContext.FilprideMonthlyNibits
                    .Where(m => m.Year == monthDate.Year &&
                                m.Month <= monthDate.Month)
                    .ToListAsync(cancellationToken);

                var nibitForThePeriod = nibitsForYearToDate
                    .FirstOrDefault(m => m.Month == monthDate.Month);

                if (!generalLedgers.Any())
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(ProfitAndLossReport));
                }

                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("PNL Report");
                var currencyFormat = "#,##0.00_);[Red](#,##0.00)";
                worksheet.View.FreezePanes(5, 1);
                var row = 1;

                #region == Column Header ==

                using (var range = worksheet.Cells[row, 1, row, 7])
                {
                    range.Merge = true;
                    range.Value = _brandingOptions.LegalName;
                    range.Style.Font.Bold = true;
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                var imagePath = _documentLogoPath;
                var imageFile = new FileInfo(imagePath);

                if (imageFile.Exists)
                {
                    var picture = await worksheet.Drawings.AddPictureAsync(Guid.NewGuid().ToString(), imageFile);
                    picture.SetPosition(1, 15, 4, 10);
                    picture.SetSize(330, 75);
                }

                worksheet.Row(row).Height = 80;

                using (var range = worksheet.Cells[row, 1, row, 7])
                {
                    range.Merge = true;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 7])
                {
                    range.Merge = true;
                    range.Value = "PNL REPORT";
                    range.Style.Font.Bold = true;
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 7])
                {
                    range.Merge = true;
                    range.Value = "As of " + monthDate.ToString("MMM yyyy");
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 7])
                {
                    range.Merge = true;
                    range.Value = $"Date and Time Generated: {DateTimeHelper.GetCurrentPhilippineTime()}";
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                if (nibitForThePeriod is null)
                {
                    AddCloseNote(worksheet.Cells[row, 1, row, 7],
                        "Monthly and year-to-date NIBIT are unavailable until month-end close.");
                }

                row += 2;
                worksheet.Cells[row, 1].Value = "L1";
                worksheet.Cells[row, 2].Value = "L2";
                worksheet.Cells[row, 3].Value = "L3";
                worksheet.Cells[row, 4].Value = "L4";
                worksheet.Cells[row, 5].Value = "L5";
                worksheet.Cells[row, 6].Value = "MONTH TO DATE";
                worksheet.Cells[row, 7].Value = "YEAR TO DATE";

                worksheet.Cells[row, 1, row, 7].Style.Font.Bold = true;

                row++;

                #endregion

                var monthToDateAccountBalances = monthToDateGeneralLedgers
                    .GroupBy(gl => gl.AccountNo)
                    .ToLookup(group => group.Key, group => group.Sum(gl =>
                        gl.Account.NormalBalance == nameof(NormalBalance.Debit)
                            ? gl.Debit - gl.Credit
                            : gl.Credit - gl.Debit));

                var yearToDateAccountBalances = generalLedgers
                    .GroupBy(gl => gl.AccountNo)
                    .ToLookup(group => group.Key, group => group.Sum(gl =>
                        gl.Account.NormalBalance == nameof(NormalBalance.Debit)
                            ? gl.Debit - gl.Credit
                            : gl.Credit - gl.Debit));

                decimal totalRevenueMonthToDate = 0;
                decimal totalRevenueYearToDate = 0;
                foreach (var account in chartOfAccounts
                             .Where(a => a.IsMain)
                             .OrderBy(a => a.AccountNumber))
                {
                    decimal grandTotalMonthToDate = 0;
                    decimal grandTotalYearToDate = 0;

                    var mainHeadingWritten = false;

                    foreach (var levelTwo in account.Children.OrderBy(l => l.AccountNumber))
                    {
                        decimal subTotalMonthToDate = 0;
                        decimal subTotalYearToDate = 0;
                        var levelTwoHeadingWritten = false;

                        foreach (var levelThree in levelTwo.Children.OrderBy(l => l.AccountNumber))
                        {
                            var levelThreeHeadingWritten = false;

                            foreach (var levelFour in levelThree.Children.OrderBy(l => l.AccountNumber))
                            {
                                var levelFourMonthToDateBalance = monthToDateAccountBalances[levelFour.AccountNumber].Sum();
                                var levelFourYearToDateBalance = yearToDateAccountBalances[levelFour.AccountNumber].Sum();
                                var visibleLevelFiveAccounts = levelFour.Children
                                    .Where(l => monthToDateAccountBalances[l.AccountNumber].Sum() != 0 ||
                                                yearToDateAccountBalances[l.AccountNumber].Sum() != 0)
                                    .OrderBy(l => l.AccountNumber)
                                    .ToList();

                                if (levelFourMonthToDateBalance == 0 &&
                                    levelFourYearToDateBalance == 0 &&
                                    visibleLevelFiveAccounts.Count == 0)
                                {
                                    continue;
                                }

                                if (!mainHeadingWritten)
                                {
                                    worksheet.Cells[row, 1].Value = account.AccountName;
                                    row++;
                                    mainHeadingWritten = true;
                                }

                                if (!levelTwoHeadingWritten)
                                {
                                    worksheet.Cells[row, 2].Value = levelTwo.AccountName;
                                    row++;
                                    levelTwoHeadingWritten = true;
                                }

                                if (!levelThreeHeadingWritten)
                                {
                                    worksheet.Cells[row, 3].Value = levelThree.AccountName;
                                    row++;
                                    levelThreeHeadingWritten = true;
                                }

                                worksheet.Cells[row, 4].Value = levelFour.AccountName;
                                worksheet.Cells[row, 6].Value = levelFourMonthToDateBalance != 0 ? levelFourMonthToDateBalance : null;
                                worksheet.Cells[row, 7].Value = levelFourYearToDateBalance != 0 ? levelFourYearToDateBalance : null;
                                subTotalMonthToDate += NetToParent(levelFour, levelTwo, levelFourMonthToDateBalance);
                                subTotalYearToDate += NetToParent(levelFour, levelTwo, levelFourYearToDateBalance);
                                row++;

                                foreach (var levelFive in visibleLevelFiveAccounts)
                                {
                                    worksheet.Cells[row, 5].Value = levelFive.AccountName;
                                    var levelFiveMonthToDateBalance = monthToDateAccountBalances[levelFive.AccountNumber].Sum();
                                    var levelFiveYearToDateBalance = yearToDateAccountBalances[levelFive.AccountNumber].Sum();
                                    worksheet.Cells[row, 6].Value = levelFiveMonthToDateBalance != 0 ? levelFiveMonthToDateBalance : null;
                                    worksheet.Cells[row, 7].Value = levelFiveYearToDateBalance != 0 ? levelFiveYearToDateBalance : null;
                                    subTotalMonthToDate += NetToParent(levelFive, levelTwo, levelFiveMonthToDateBalance);
                                    subTotalYearToDate += NetToParent(levelFive, levelTwo, levelFiveYearToDateBalance);
                                    row++;
                                }
                            }
                        }

                        if (!levelTwoHeadingWritten)
                        {
                            continue;
                        }

                        worksheet.Cells[row, 2].Value = $"TOTAL {levelTwo.AccountName.ToUpper()}";
                        worksheet.Cells[row, 2].Style.Font.Bold = true;
                        worksheet.Cells[row, 6].Value = subTotalMonthToDate != 0 ? subTotalMonthToDate : null;
                        worksheet.Cells[row, 7].Value = subTotalYearToDate != 0 ? subTotalYearToDate : null;
                        worksheet.Cells[row, 6, row, 7].Style.Font.Bold = true;
                        worksheet.Cells[row, 6, row, 7].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        worksheet.Cells[row, 6, row, 7].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                        grandTotalMonthToDate += NetToParent(levelTwo, account, subTotalMonthToDate);
                        grandTotalYearToDate += NetToParent(levelTwo, account, subTotalYearToDate);
                        row++;
                    }

                    worksheet.Cells[row, 1].Value = $"TOTAL {account.AccountName.ToUpper()}";
                    worksheet.Cells[row, 1].Style.Font.Bold = true;
                    worksheet.Cells[row, 6].Value = grandTotalMonthToDate != 0 ? grandTotalMonthToDate : null;
                    worksheet.Cells[row, 7].Value = grandTotalYearToDate != 0 ? grandTotalYearToDate : null;
                    worksheet.Cells[row, 6, row, 7].Style.Font.Bold = true;
                    worksheet.Cells[row, 6, row, 7].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    worksheet.Cells[row, 6, row, 7].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                    row++;

                    if (account.AccountName.Contains("Revenue"))
                    {
                        totalRevenueMonthToDate = grandTotalMonthToDate;
                        totalRevenueYearToDate = grandTotalYearToDate;
                    }

                    if (account.AccountName.Contains("Cost of Goods Sold"))
                    {
                        var totalGrossMarginMonthToDate = totalRevenueMonthToDate - grandTotalMonthToDate;
                        var totalGrossMarginYearToDate = totalRevenueYearToDate - grandTotalYearToDate;

                        worksheet.Cells[row, 1].Value = "TOTAL GROSS MARGIN";
                        worksheet.Cells[row, 1].Style.Font.Bold = true;
                        worksheet.Cells[row, 6].Value = totalGrossMarginMonthToDate != 0 ? totalGrossMarginMonthToDate : null;
                        worksheet.Cells[row, 7].Value = totalGrossMarginYearToDate != 0 ? totalGrossMarginYearToDate : null;
                        worksheet.Cells[row, 6, row, 7].Style.Font.Bold = true;
                        worksheet.Cells[row, 6, row, 7].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        worksheet.Cells[row, 6, row, 7].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                        row++;
                    }

                }

                worksheet.Cells[row + 1, 1].Value = "NIBIT";
                worksheet.Cells[row + 1, 6].Value = nibitForThePeriod?.NetIncome != 0 ? nibitForThePeriod?.NetIncome : null;
                // Year-to-date NIBIT is shown only once the selected month is closed, so every month in the sum is closed.
                var nibitYearToDate = nibitForThePeriod is null ? 0m : nibitsForYearToDate.Sum(n => n.NetIncome);
                worksheet.Cells[row + 1, 7].Value = nibitYearToDate != 0 ? nibitYearToDate : null;
                worksheet.Cells[row + 1, 1].Style.Font.Bold = true;
                worksheet.Cells[row + 1, 6, row + 1, 7].Style.Font.Bold = true;
                worksheet.Cells[row + 1, 6, row + 1, 7].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                worksheet.Cells[row + 1, 6, row + 1, 7].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;

                worksheet.Cells["F:G"].Style.Numberformat.Format = currencyFormat;

                worksheet.Cells.AutoFitColumns();
                for (var i = 1; i <= 4; i++)
                {
                    worksheet.Column(i).Width = 4.5;
                }
                worksheet.Column(5).Width = 50;

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate profit and loss report excel file", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"PNL Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate profit and loss report excel file");
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(ProfitAndLossReport));
            }
        }

        #endregion

        [HttpGet]
        public IActionResult LevelOneReport()
        {
            return View();
        }

        #region -- Generated Level One Report as Quest PDF

        public async Task<IActionResult> GenerateLevelOneReport(DateOnly monthDate, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                TempData["error"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(LevelOneReport));
            }

            try
            {
                var firstDayOfMonth = new DateOnly(monthDate.Year, monthDate.Month, 1);
                var lastDayOfMonth = firstDayOfMonth.AddMonths(1).AddDays(-1);

                var generalLedgers = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Include(gl => gl.Account) // Level 4
                    .ThenInclude(ac => ac.ParentAccount) // Level 3
                    .ThenInclude(ac => ac!.ParentAccount) // Level 2
                    .ThenInclude(ac => ac!.ParentAccount) // Level 1
                    .Where(gl =>
                        gl.Date >= firstDayOfMonth &&
                        gl.Date <= lastDayOfMonth)
                    .ToListAsync(cancellationToken);

                if (!generalLedgers.Any())
                {
                    TempData["info"] = "No records found!";
                    return RedirectToAction(nameof(LevelOneReport));
                }

                var document = Document.Create(container =>
                {
                    container.Page(page =>
                    {
                        #region -- Page Setup

                            page.Size(PageSizes.Letter.Portrait());
                            page.Margin(20);
                            page.DefaultTextStyle(x => x.FontSize(10).FontFamily("Lato"));

                        #endregion

                        #region -- Header

                            var imgFilprideLogoPath = _documentLogoPath;

                            page.Header().Height(140).Column(column =>
                            {
                                column.Item().Text(_brandingOptions.LegalName).FontSize(16).SemiBold().AlignCenter();

                                column.Item().AlignCenter().Row(row =>
                                {
                                    row.Spacing(10);
                                    row.ConstantItem(150).Height(45)
                                        .Image(QuestPDF.Infrastructure.Image.FromFile(imgFilprideLogoPath)).FitHeight().FitWidth();
                                    row.Spacing(10);
                                });

                                column.Item().Text("Level 1").FontSize(14).SemiBold().AlignCenter();
                                column.Item().Text($"As Of: {monthDate:MMM yyyy}").SemiBold().AlignCenter();
                            });

                        #endregion

                        #region -- Content

                        page.Content().PaddingTop(10).Table(table =>
                        {
                            #region -- Columns Definition

                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                });

                            #endregion

                            #region -- Table Header

                                table.Header(header =>
                                {
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("Account Number").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("Account Name").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("Debit").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("Credit").SemiBold();
                                });

                            #endregion

                             #region -- Loop to Show Records

                                 var groupByLevelOne = generalLedgers
                                     .OrderBy(gl => gl.Account.AccountNumber)
                                     .GroupBy(gl =>
                                     {
                                         // Traverse the account hierarchy to find the top-level parent account
                                         var currentAccount = gl.Account;
                                         while (currentAccount.ParentAccount != null)
                                         {
                                             currentAccount = currentAccount.ParentAccount;
                                         }
                                         // Return the top-level parent account (mother account)
                                         return new { currentAccount.AccountNumber, currentAccount.AccountName };
                                     });

                                 decimal nibit = 0;

                                foreach (var record in groupByLevelOne)
                                {
                                    var creditPosition = record
                                        .Sum(g => g.Account.NormalBalance == nameof(NormalBalance.Debit)
                                            ? g.Debit - g.Credit
                                            : g.Credit - g.Debit);
                                    table.Cell().Border(0.5f).Padding(3).Text(record.Key.AccountNumber);
                                    table.Cell().Border(0.5f).Padding(3).Text(record.Key.AccountName);
                                    if (record.First().Account.FinancialStatementType == nameof(FinancialStatementType.BalanceSheet))
                                    {
                                        table.Cell().Border(0.5f).Padding(3).AlignRight().Text(record.Sum(g => g.Account.NormalBalance == nameof(NormalBalance.Debit) ?
                                            g.Debit - g.Credit :
                                            g.Credit - g.Debit).ToString(SD.Two_Decimal_Format));
                                        table.Cell().Border(0.5f);
                                    }
                                    else
                                    {
                                        table.Cell().Border(0.5f);
                                        table.Cell().Border(0.5f).Padding(3).AlignRight().Text(creditPosition.ToString(SD.Two_Decimal_Format));

                                        if (nibit == 0)
                                        {
                                            nibit += creditPosition;
                                            continue;
                                        }

                                        nibit -= creditPosition;
                                    }
                                }

                            #endregion

                            #region -- Create Table Cell for Totals

                                table.Cell().ColumnSpan(2).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text("NIBIT").SemiBold();
                               table.Cell().ColumnSpan(2).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(nibit.ToString(SD.Two_Decimal_Format)).SemiBold();

                            #endregion

                        });

                        #endregion

                        #region -- Footer

                        page.Footer().AlignRight().Text(x =>
                        {
                            x.Span("Page ");
                            x.CurrentPageNumber();
                            x.Span(" of ");
                            x.TotalPages();
                        });

                        #endregion
                    });
                });

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate level one report quest pdf", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var pdfBytes = document.GeneratePdf();
                return File(pdfBytes, "application/pdf");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate level one report quest pdf. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(LevelOneReport));
            }
        }

        #endregion

        #region -- Generate Level One Report as Excel File --

        [HttpPost]
        public async Task<IActionResult> LevelOneReport(DateOnly monthDate, CancellationToken cancellationToken)
        {
            try
            {
                if (monthDate == default)
                {
                    return BadRequest();
                }

                var monthEnd = new DateOnly(monthDate.Year, monthDate.Month, 1).AddMonths(1).AddDays(-1);
                var yearStart = new DateOnly(monthDate.Year, 1, 1);

                // Same filter and grouping as the Trial Balance; all entries up to monthEnd equal its ending balance.
                var ledgerTotals = await _dbContext.FilprideGeneralLedgerBooks
                    .Where(entry => entry.IsPosted && entry.Date <= monthEnd)
                    .GroupBy(entry => entry.AccountId)
                    .Select(entries => new
                    {
                        AccountId = entries.Key,
                        YearDebitTotal = entries.Sum(entry => entry.Date >= yearStart ? entry.Debit : 0m),
                        YearCreditTotal = entries.Sum(entry => entry.Date >= yearStart ? entry.Credit : 0m),
                        DebitTotal = entries.Sum(entry => entry.Debit),
                        CreditTotal = entries.Sum(entry => entry.Credit)
                    })
                    .ToDictionaryAsync(totals => totals.AccountId, cancellationToken);

                var accounts = await _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .ToListAsync(cancellationToken);

                var childrenByParentId = accounts.ToLookup(account => account.ParentAccountId);
                var balances = new Dictionary<int, (decimal Ytd, bool HasActivity)>();

                (decimal Ytd, bool HasActivity) ComputeBalance(FilprideChartOfAccount account)
                {
                    var ytd = 0m;
                    var hasActivity = false;

                    if (ledgerTotals.TryGetValue(account.AccountId, out var totals))
                    {
                        var sign = account.NormalBalance == nameof(NormalBalance.Debit) ? 1 : -1;
                        var isBalanceSheet = account.FinancialStatementType == nameof(FinancialStatementType.BalanceSheet);
                        var ytdDebit = isBalanceSheet ? totals.DebitTotal : totals.YearDebitTotal;
                        var ytdCredit = isBalanceSheet ? totals.CreditTotal : totals.YearCreditTotal;

                        ytd = sign * (ytdDebit - ytdCredit);
                        hasActivity = ytdDebit != 0 || ytdCredit != 0;
                    }

                    foreach (var child in childrenByParentId[account.AccountId])
                    {
                        var childBalance = ComputeBalance(child);
                        ytd += NetToParent(child, account, childBalance.Ytd);
                        hasActivity |= childBalance.HasActivity;
                    }

                    balances[account.AccountId] = (ytd, hasActivity);
                    return balances[account.AccountId];
                }

                var levelOneAccounts = accounts
                    .Where(account => account.Level == 1)
                    .OrderBy(account => account.AccountNumber)
                    .ToList();

                foreach (var account in levelOneAccounts)
                {
                    ComputeBalance(account);
                }

                var visibleAccounts = accounts
                    .Where(account => balances.TryGetValue(account.AccountId, out var balance) && balance.HasActivity)
                    .ToList();

                if (visibleAccounts.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(LevelOneReport));
                }

                var balanceSheetAccounts = levelOneAccounts
                    .Where(account => account.FinancialStatementType == nameof(FinancialStatementType.BalanceSheet))
                    .ToList();
                var profitAndLossAccounts = levelOneAccounts.Except(balanceSheetAccounts).ToList();

                // Liabilities and Equity are the credit-normal balance sheet accounts.
                var totalLiabilitiesAndEquity = balanceSheetAccounts
                    .Where(account => account.NormalBalance == nameof(NormalBalance.Credit))
                    .Sum(account => balances[account.AccountId].Ytd);

                // Equity here holds no retained earnings or current income, so this gap should equal the NIBIT below.
                var totalAssets = balanceSheetAccounts
                    .Where(account => account.NormalBalance == nameof(NormalBalance.Debit))
                    .Sum(account => balances[account.AccountId].Ytd);
                var netAssets = totalAssets - totalLiabilitiesAndEquity;

                var nibitsForYearToDate = await _dbContext.FilprideMonthlyNibits
                    .Where(m => m.Year == monthDate.Year &&
                                m.Month <= monthDate.Month)
                    .ToListAsync(cancellationToken);

                // The P&L amounts are year-to-date, so NIBIT is too; it exists only once the selected month is closed.
                decimal? nibit = nibitsForYearToDate.Any(m => m.Month == monthDate.Month)
                    ? nibitsForYearToDate.Sum(m => m.NetIncome)
                    : null;
                var netAssetsDiff = netAssets - nibit;

                var deepestLevel = visibleAccounts.Max(account => account.Level);
                var currencyFormat = "#,##0.00_);[Red](#,##0.00)";

                using var package = new ExcelPackage();

                await AddLevelAccountSheet("ALL", deepestLevel);

                for (var maxLevel = deepestLevel - 1; maxLevel >= 1; maxLevel--)
                {
                    await AddLevelAccountSheet($"Level {maxLevel}", maxLevel);
                }

                async Task AddLevelAccountSheet(string sheetName, int maxLevel)
                {
                    var amountColumn = maxLevel + 1;
                    var worksheet = package.Workbook.Worksheets.Add(sheetName);
                    worksheet.View.FreezePanes(5, 1);
                    var row = 1;

                    #region == Top of Header ==

                    using (var range = worksheet.Cells[row, 1, row, amountColumn])
                    {
                        range.Merge = true;
                        range.Value = _brandingOptions.LegalName;
                        range.Style.Font.Bold = true;
                    }
                    row++;

                    var imagePath = _documentLogoPath;
                    var imageFile = new FileInfo(imagePath);

                    if (imageFile.Exists)
                    {
                        var picture = await worksheet.Drawings.AddPictureAsync(Guid.NewGuid().ToString(), imageFile);
                        picture.SetPosition(1, 15, 1, -85);
                        picture.SetSize(330, 75);
                    }

                    worksheet.Row(row).Height = 80;

                    using (var range = worksheet.Cells[row, 1, row, amountColumn])
                    {
                        range.Merge = true;
                    }
                    row++;
                    using (var range = worksheet.Cells[row, 1, row, amountColumn])
                    {
                        range.Merge = true;
                        range.Value = "BALANCE SHEET";
                        range.Style.Font.Bold = true;
                    }
                    row++;
                    using (var range = worksheet.Cells[row, 1, row, amountColumn])
                    {
                        range.Merge = true;
                        range.Value = "As of " + monthDate.ToString("MMM yyyy");
                    }
                    row++;

                    using (var range = worksheet.Cells[row, 1, row, amountColumn])
                    {
                        range.Merge = true;
                        range.Value = $"Date and Time Generated: {DateTimeHelper.GetCurrentPhilippineTime()}";
                    }
                    row++;
                    using (var range = worksheet.Cells[1, 1, row, amountColumn])
                    {
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    }

                    #endregion

                    row++;

                    for (var level = 1; level <= maxLevel; level++)
                    {
                        worksheet.Cells[row, level].Value = $"L{level}";
                    }
                    worksheet.Cells[row, 1, row, maxLevel].Style.Font.Bold = true;
                    row++;

                    void WriteAccountRows(FilprideChartOfAccount account)
                    {
                        var balance = balances[account.AccountId];
                        if (!balance.HasActivity)
                        {
                            return;
                        }

                        // Accounts at the sheet's last level show their rolled-up total without children.
                        var children = account.Level >= maxLevel
                            ? []
                            : childrenByParentId[account.AccountId]
                                .Where(child => balances[child.AccountId].HasActivity)
                                .OrderBy(child => child.AccountNumber)
                                .ToList();

                        worksheet.Cells[row, account.Level].Value = account.AccountName;

                        if (children.Count == 0)
                        {
                            worksheet.Cells[row, amountColumn].Value = balance.Ytd;
                            worksheet.Cells[row, amountColumn].Style.Numberformat.Format = currencyFormat;
                            row++;
                            return;
                        }

                        row++;

                        foreach (var child in children)
                        {
                            WriteAccountRows(child);
                        }

                        worksheet.Cells[row, account.Level].Value = $"Total {account.AccountName}";
                        worksheet.Cells[row, amountColumn].Value = balance.Ytd;
                        worksheet.Cells[row, amountColumn].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, account.Level, row, amountColumn].Style.Font.Bold = true;
                        row++;
                    }

                    void WriteTotalRow(string label, decimal? amount)
                    {
                        worksheet.Cells[row, 1].Value = label;
                        worksheet.Cells[row, amountColumn].Value = amount;
                        worksheet.Cells[row, amountColumn].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 1, row, amountColumn].Style.Font.Bold = true;
                        row++;
                    }

                    foreach (var account in balanceSheetAccounts)
                    {
                        WriteAccountRows(account);
                    }

                    WriteTotalRow("Total Liability and Stockholder's Equity", totalLiabilitiesAndEquity);
                    WriteTotalRow("Assets less Total Liabilities and Equity", netAssets);

                    row++;

                    using (var range = worksheet.Cells[row, 1, row + 1, amountColumn])
                    {
                        worksheet.Cells[row, 1, row, amountColumn].Merge = true;
                        worksheet.Cells[row, 1].Value = "PROFIT AND LOSS STATEMENT";
                        worksheet.Cells[row + 1, 1, row + 1, amountColumn].Merge = true;
                        worksheet.Cells[row + 1, 1].Value = "For the Period Ended " + monthDate.ToString("MMM yyyy");
                        range.Style.Font.Bold = true;
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    }
                    row += 2;

                    foreach (var account in profitAndLossAccounts)
                    {
                        WriteAccountRows(account);
                    }

                    WriteTotalRow("NIBIT/CURRENT INCOME", nibit);
                    worksheet.Cells[row - 1, amountColumn].Style.Font.UnderLine = true;
                    worksheet.Cells[row - 1, amountColumn].Style.Font.UnderLineType = ExcelUnderLineType.Double;
                    WriteTotalRow(string.Empty, netAssetsDiff);

                    if (nibit is null)
                    {
                        AddCloseNote(worksheet.Cells[row, 1, row, amountColumn],
                            "NIBIT is unavailable until month-end close.");
                    }

                    // Narrow level columns; names spill right into empty cells, the last level column holds the overflow.
                    for (var column = 1; column < maxLevel; column++)
                    {
                        worksheet.Column(column).Width = 4;
                    }
                    worksheet.Column(maxLevel).Width = 40;
                    worksheet.Column(amountColumn).Width = 20;
                }

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate level one report excel file", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Level Account Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate level one report excel file");
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(LevelOneReport));
            }
        }

        #endregion

        [HttpGet]
        public IActionResult TrialBalanceReport()
        {
            return View();
        }

        #region -- Generated Trial Balance Report as Quest PDF

        public async Task<IActionResult> GenerateTrialBalanceReport(ViewModelBook model, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(TrialBalanceReport));
            }

            try
            {
                var currentLedgers = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Include(gl => gl.Account) // Level 4
                    .ThenInclude(ac => ac.ParentAccount) // Level 3
                    .ThenInclude(ac => ac!.ParentAccount) // Level 2
                    .ThenInclude(ac => ac!.ParentAccount) // Level 1
                    .Where(gl =>
                        gl.Date >= model.DateFrom &&
                        gl.Date <= model.DateTo)
                    .ToListAsync(cancellationToken);

                var priorLedgers = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Include(gl => gl.Account) // Level 4
                    .ThenInclude(ac => ac.ParentAccount) // Level 3
                    .ThenInclude(ac => ac!.ParentAccount) // Level 2
                    .ThenInclude(ac => ac!.ParentAccount) // Level 1
                    .Where(gl =>
                        gl.Date < model.DateFrom)
                    .ToListAsync(cancellationToken);

                var chartOfAccounts = await _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .OrderBy(coa => coa.AccountNumber)
                    .ToListAsync(cancellationToken);

                if (!currentLedgers.Any() || !priorLedgers.Any())
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(TrialBalanceReport));
                }

                var document = Document.Create(container =>
                {
                    container.Page(page =>
                    {
                        #region -- Page Setup

                            page.Size(PageSizes.Letter.Portrait());
                            page.Margin(20);
                            page.DefaultTextStyle(x => x.FontSize(8).FontFamily("Lato"));

                        #endregion

                        #region -- Header

                            var imgFilprideLogoPath = _documentLogoPath;

                            page.Header().Height(140).Column(column =>
                            {
                                column.Item().Text(_brandingOptions.LegalName).FontSize(16).SemiBold().AlignCenter();

                                column.Item().AlignCenter().Row(row =>
                                {
                                    row.Spacing(10);
                                    row.ConstantItem(150).Height(45)
                                        .Image(QuestPDF.Infrastructure.Image.FromFile(imgFilprideLogoPath)).FitHeight().FitWidth();
                                    row.Spacing(10);
                                });

                                column.Item().Text("TRIAL BALANCE").FontSize(14).SemiBold().AlignCenter();
                                column.Item().Text($"For the Period {model.DateFrom.ToString("MMM dd")} to {model.DateTo.ToString(SD.Date_Format)}").SemiBold().AlignCenter();
                            });

                        #endregion

                        #region -- Content

                        page.Content().PaddingTop(10).Table(table =>
                        {
                            #region -- Columns Definition

                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                    columns.RelativeColumn();
                                });

                            #endregion

                            #region -- Table Header

                                table.Header(header =>
                                {
                                    header.Cell().ColumnSpan(4).Background(Colors.Grey.Lighten1).Border(0.5f);
                                    header.Cell().ColumnSpan(2).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("BEG BALANCES").SemiBold();
                                    header.Cell().ColumnSpan(2).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("TRANSACTIONS FOR THE PERIOD").SemiBold();
                                    header.Cell().ColumnSpan(2).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("ENDING BALANCES").SemiBold();

                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("Account Number").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("Account Name").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("Normal Balance").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("Level").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("DR").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("CR").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("DR").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("CR").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("DR").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("CR").SemiBold();
                                });

                            #endregion

                            #region -- Loop to Show Records

                                 decimal totalBeginningDr = 0;
                                 decimal totalBeginningCr = 0;
                                 decimal totalcurrentDr = 0;
                                 decimal totalcurrentCr = 0;
                                 decimal totalEndingDr = 0;
                                 decimal totalEndingCr = 0;

                                foreach (var record in chartOfAccounts.OrderBy(a => a.AccountNumber))
                                {
                                    var beginningDr = priorLedgers.Where(p => p.AccountNo == record.AccountNumber).Sum(p => p.Debit);
                                    var beginningCr = priorLedgers.Where(p => p.AccountNo == record.AccountNumber).Sum(p => p.Credit);
                                    var currentDr = currentLedgers.Where(p => p.AccountNo == record.AccountNumber).Sum(p => p.Debit);
                                    var currentCr = currentLedgers.Where(p => p.AccountNo == record.AccountNumber).Sum(p => p.Credit);

                                    table.Cell().Border(0.5f).Padding(3).Text(record.AccountNumber);
                                    table.Cell().Border(0.5f).Padding(3).Text(record.AccountName);
                                    table.Cell().Border(0.5f).Padding(3).Text(record.NormalBalance);
                                    table.Cell().Border(0.5f).Padding(3).AlignCenter().Text(record.Level.ToString());
                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(beginningDr != 0 ? beginningDr.ToString(SD.Two_Decimal_Format) : null);
                                    totalBeginningDr += beginningDr;
                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(beginningCr != 0 ? beginningCr.ToString(SD.Two_Decimal_Format) : null);
                                    totalBeginningCr += beginningCr;
                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(currentDr != 0 ? currentDr.ToString(SD.Two_Decimal_Format) : null);
                                    totalcurrentDr += currentDr;
                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(currentCr != 0 ? currentCr.ToString(SD.Two_Decimal_Format) : null);
                                    totalcurrentCr += currentCr;

                                    var endingDr = beginningDr + currentDr - beginningCr - currentCr;
                                    var endingCr = beginningCr + currentCr - beginningDr - currentDr;

                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(endingDr != 0 ? endingDr.ToString(SD.Two_Decimal_Format) : null);
                                    totalEndingDr += endingDr;
                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(endingCr != 0 ? endingCr.ToString(SD.Two_Decimal_Format) : null);
                                    totalEndingCr += endingCr;
                                }

                            #endregion

                            #region -- Create Table Cell for Totals

                               table.Cell().ColumnSpan(4).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text("TOTALS").SemiBold();
                               table.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(totalBeginningDr.ToString(SD.Two_Decimal_Format)).SemiBold();
                               table.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(totalBeginningCr.ToString(SD.Two_Decimal_Format)).SemiBold();
                               table.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(totalcurrentDr.ToString(SD.Two_Decimal_Format)).SemiBold();
                               table.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(totalcurrentCr.ToString(SD.Two_Decimal_Format)).SemiBold();
                               table.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(totalEndingDr.ToString(SD.Two_Decimal_Format)).SemiBold();
                               table.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(totalEndingCr.ToString(SD.Two_Decimal_Format)).SemiBold();

                               var beginningGrandTotal = totalBeginningDr - totalBeginningCr;
                               table.Cell().ColumnSpan(6).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(beginningGrandTotal != 0 ? beginningGrandTotal.ToString(SD.Two_Decimal_Format) : null).SemiBold();
                               var currentGrandTotal = totalcurrentDr - totalcurrentCr;
                               table.Cell().ColumnSpan(2).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(currentGrandTotal != 0 ? currentGrandTotal.ToString(SD.Two_Decimal_Format) : null).SemiBold();
                               var endingGrandTotal = totalEndingDr - totalEndingCr;
                               table.Cell().ColumnSpan(2).Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignRight().Text(endingGrandTotal != 0 ? endingGrandTotal.ToString(SD.Two_Decimal_Format) : null).SemiBold();

                            #endregion

                        });

                        #endregion

                        #region -- Footer

                        page.Footer().AlignRight().Text(x =>
                        {
                            x.Span("Page ");
                            x.CurrentPageNumber();
                            x.Span(" of ");
                            x.TotalPages();
                        });

                        #endregion
                    });
                });

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate trial balance report quest pdf", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var pdfBytes = document.GeneratePdf();
                return File(pdfBytes, "application/pdf");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate trial balance report quest pdf. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(TrialBalanceReport));
            }
        }

        #endregion

        #region -- Generate Trial Balance Report Excel File --

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TrialBalanceReport(DateOnly monthDate, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid || monthDate == default)
            {
                TempData["warning"] = "Select a valid month.";
                return RedirectToAction(nameof(TrialBalanceReport));
            }

            try
            {
                var monthStart = new DateOnly(monthDate.Year, monthDate.Month, 1);
                var monthEnd = new DateOnly(monthDate.Year, monthDate.Month, DateTime.DaysInMonth(monthDate.Year, monthDate.Month));

                var ledgerTotals = _dbContext.FilprideGeneralLedgerBooks
                    .Where(entry => entry.IsPosted && entry.Date <= monthEnd)
                    .GroupBy(entry => entry.AccountId)
                    .Select(entries => new
                    {
                        AccountId = entries.Key,
                        BeginningDebitTotal = entries.Sum(entry => entry.Date < monthStart ? entry.Debit : 0m),
                        BeginningCreditTotal = entries.Sum(entry => entry.Date < monthStart ? entry.Credit : 0m),
                        DebitTotal = entries.Sum(entry => entry.Date >= monthStart ? entry.Debit : 0m),
                        CreditTotal = entries.Sum(entry => entry.Date >= monthStart ? entry.Credit : 0m)
                    });

                var accounts = _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .AsNoTracking();

                var trialBalance = await (
                    from totals in ledgerTotals
                    join account in accounts on totals.AccountId equals account.AccountId
                    orderby account.AccountNumber
                    select new
                    {
                        Account = account,
                        totals.BeginningDebitTotal,
                        totals.BeginningCreditTotal,
                        totals.DebitTotal,
                        totals.CreditTotal
                    }).ToListAsync(cancellationToken);

                if (trialBalance.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(TrialBalanceReport));
                }

                var reportSections = new[]
                {
                    new
                    {
                        Name = "ASSET",
                        Balances = trialBalance
                            .Where(pb => pb.Account.AccountType == "Asset")
                            .ToList(),
                        IsDebitNormal = true
                    },
                    new
                    {
                        Name = "LIABILITIES",
                        Balances = trialBalance
                            .Where(pb => pb.Account.AccountType == "Liabilities")
                            .ToList(),
                        IsDebitNormal = false
                    },
                    new
                    {
                        Name = "STOCKHOLDERS EQUITY",
                        Balances = trialBalance
                            .Where(pb => pb.Account.AccountType != "Asset" &&
                                         pb.Account.AccountType != "Liabilities")
                            .ToList(),
                        IsDebitNormal = false
                    }
                };

                // Create the Excel package
                using var package = new ExcelPackage();
                // Add a new worksheet to the Excel package
                var worksheet = package.Workbook.Worksheets.Add("TrialBalance");
                var alignmentCenter = ExcelHorizontalAlignment.Center;

                // Set the column headers
                worksheet.Cells["B1"].Value = _brandingOptions.LegalName;
                worksheet.Cells["B1"].Style.HorizontalAlignment = alignmentCenter;

                var imagePath = _documentLogoPath;
                var imageFile = new FileInfo(imagePath);

                if (imageFile.Exists)
                {
                    worksheet.Column(2).Width = 80;
                    worksheet.Row(2).Height = 80;
                    var picture = await worksheet.Drawings.AddPictureAsync(Guid.NewGuid().ToString(), imageFile);
                    picture.SetPosition(1, 15, 1, 15);
                    picture.SetSize(330, 75);
                }

                worksheet.Cells["B3"].Value = "TRIAL BALANCE";
                worksheet.Cells["B3"].Style.HorizontalAlignment = alignmentCenter;
                worksheet.Cells["B4"].Value = $"For {monthStart:MMMM yyyy}";
                worksheet.Cells["B4"].Style.HorizontalAlignment = alignmentCenter;
                worksheet.Cells["B5"].Value = $"Date and Time Generated: {DateTimeHelper.GetCurrentPhilippineTime()}";
                worksheet.Cells["B5"].Style.HorizontalAlignment = alignmentCenter;

                worksheet.Cells["A7"].Value = "ACCOUNT NUMBER";
                worksheet.Cells["B7"].Value = "ACCOUNT NAME";
                worksheet.Cells["C7"].Value = "NORMAL BALANCE";
                worksheet.Cells["D7"].Value = "LEVEL";
                worksheet.Cells["E7"].Value = "BEGINNING BALANCES";

                var mergedCellTransForThePeriod = worksheet.Cells["F6:G6"];
                mergedCellTransForThePeriod.Merge = true;
                mergedCellTransForThePeriod.Value = "TRANSACTIONS FOR THE PERIOD";
                mergedCellTransForThePeriod.Style.HorizontalAlignment = alignmentCenter;

                worksheet.Cells["H7"].Value = "ENDING BALANCES";

                worksheet.Cells["F7"].Value = "DR";
                worksheet.Cells["G7"].Value = "CR";

                // Apply styling to the header row
                using (var range = worksheet.Cells["A7:H7"])
                {
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                worksheet.Cells["E:H"].Style.Numberformat.Format = "#,##0.00_);[Red](#,##0.00)";

                var row = 8;
                var totalLiabilitiesBeginning = 0m;
                var totalLiabilitiesEnding = 0m;
                var totalStockholdersEquityBeginning = 0m;
                var totalStockholdersEquityEnding = 0m;
                var totalCurrentDr = 0m;
                var totalCurrentCr = 0m;

                foreach (var section in reportSections.Where(s => s.Balances.Any()))
                {
                    var sectionBeginningBalance = 0m;
                    var sectionEndingBalance = 0m;

                    foreach (var record in section.Balances)
                    {
                        var account = record.Account;
                        var isDebitNormal = account.NormalBalance == nameof(NormalBalance.Debit);
                        var beginningBalance = isDebitNormal
                            ? record.BeginningDebitTotal - record.BeginningCreditTotal
                            : record.BeginningCreditTotal - record.BeginningDebitTotal;
                        var currentDr = record.DebitTotal;
                        var currentCr = record.CreditTotal;
                        var netMovement = isDebitNormal ? currentDr - currentCr : currentCr - currentDr;
                        var endingBalance = beginningBalance + netMovement;

                        var sectionBalanceSign = section.IsDebitNormal == isDebitNormal ? 1 : -1;

                        sectionBeginningBalance += sectionBalanceSign * beginningBalance;
                        sectionEndingBalance += sectionBalanceSign * endingBalance;

                        worksheet.Cells[row, 1].Value = account.AccountNumber;
                        worksheet.Cells[row, 2].Value = account.AccountName;
                        worksheet.Cells[row, 3].Value = account.NormalBalance;
                        worksheet.Cells[row, 4].Value = account.Level;
                        worksheet.Cells[row, 5].Value = beginningBalance;
                        worksheet.Cells[row, 6].Value = currentDr != 0 ? currentDr : null;
                        worksheet.Cells[row, 7].Value = currentCr != 0 ? currentCr : null;
                        worksheet.Cells[row, 8].Value = endingBalance != 0 ? endingBalance : null;

                        totalCurrentDr += currentDr;
                        totalCurrentCr += currentCr;
                        row++;
                    }

                    if (section.Name == "LIABILITIES")
                    {
                        totalLiabilitiesBeginning = sectionBeginningBalance;
                        totalLiabilitiesEnding = sectionEndingBalance;
                    }
                    else if (section.Name == "STOCKHOLDERS EQUITY")
                    {
                        totalStockholdersEquityBeginning = sectionBeginningBalance;
                        totalStockholdersEquityEnding = sectionEndingBalance;
                    }

                    worksheet.Cells[row, 1].Value = $"TOTAL {section.Name}";
                    worksheet.Cells[row, 5].Value = sectionBeginningBalance;
                    worksheet.Cells[row, 6].Value = null;
                    worksheet.Cells[row, 7].Value = null;
                    worksheet.Cells[row, 8].Value = sectionEndingBalance;

                    using (var range = worksheet.Cells[row, 1, row, 8])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Border.Top.Style = ExcelBorderStyle.Double;
                        range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                    }

                    row++;

                }

                worksheet.Cells[row, 1].Value = "TOTAL LIABILITIES & STOCKHOLDERS EQUITY";
                worksheet.Cells[row, 5].Value = totalLiabilitiesBeginning + totalStockholdersEquityBeginning;
                worksheet.Cells[row, 6].Value = null;
                worksheet.Cells[row, 7].Value = null;
                worksheet.Cells[row, 8].Value = totalLiabilitiesEnding + totalStockholdersEquityEnding;

                using (var range = worksheet.Cells[row, 1, row, 8])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                row++;

                row++;
                worksheet.Cells[row, 2].Value = "TOTAL";
                worksheet.Cells[row, 5].Value = null;
                worksheet.Cells[row, 6].Value = totalCurrentDr;
                worksheet.Cells[row, 7].Value = totalCurrentCr;
                worksheet.Cells[row, 8].Value = null;

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                using (var range = worksheet.Cells[row, 5, row, 8])
                {
                    range.Style.Border.Top.Style = ExcelBorderStyle.Double;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate trial balance report excel file", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                // Convert the Excel package to a byte array
                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"Trial Balance Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate trial balance report excel file");
                TempData["error"] = ex.Message;

                return RedirectToAction(nameof(TrialBalanceReport));
            }
        }

        #endregion -- Trial Balance Report Excel File --

        [HttpGet]
        public IActionResult BalanceSheetReport()
        {
            return View();
        }

        #region -- Generated Balance Sheet Report as Quest PDF

        public async Task<IActionResult> GenerateBalanceSheetReport(DateOnly monthDate, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(BalanceSheetReport));
            }

            try
            {
                var firstDayOfMonth = new DateOnly(monthDate.Year, monthDate.Month, 1);
                var lastDayOfMonth = firstDayOfMonth.AddMonths(1).AddDays(-1);

                var generalLedgers = await _dbContext.FilprideGeneralLedgerBooks
                    .IgnoreQueryFilters()
                    .Include(gl => gl.Account)
                    .Where(gl =>
                        gl.Date <= lastDayOfMonth)
                    .ToListAsync(cancellationToken);

                var chartOfAccounts = await _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .Include(coa => coa.Children)
                    .OrderBy(coa => coa.AccountNumber)
                    .Where(coa => coa.FinancialStatementType == nameof(FinancialStatementType.BalanceSheet))
                    .ToListAsync(cancellationToken);

                var nibitForThePeriod = await _dbContext.FilprideMonthlyNibits
                    .FirstOrDefaultAsync(m => m.Year == monthDate.Year &&
                                              m.Month == monthDate.Month, cancellationToken);

                if (nibitForThePeriod == null)
                {
                    if (nibitForThePeriod == null)
                    {
                        TempData["info"] = "NIBIT For The Period not found. Contact MIS-Enterprise.";
                        return RedirectToAction(nameof(BalanceSheetReport));
                    }
                }

                if (!generalLedgers.Any())
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(BalanceSheetReport));
                }

                var document = Document.Create(container =>
                {
                    container.Page(page =>
                    {
                        #region -- Page Setup

                            page.Size(PageSizes.Letter.Portrait());
                            page.Margin(20);
                            page.DefaultTextStyle(x => x.FontSize(10).FontFamily("Lato"));

                        #endregion

                        #region -- Header

                            var imgFilprideLogoPath = _documentLogoPath;

                            page.Header().Height(140).Column(column =>
                            {
                                column.Item().Text(_brandingOptions.LegalName).FontSize(16).SemiBold().AlignCenter();

                                column.Item().AlignCenter().Row(row =>
                                {
                                    row.Spacing(10);
                                    row.ConstantItem(150).Height(45)
                                        .Image(QuestPDF.Infrastructure.Image.FromFile(imgFilprideLogoPath)).FitHeight().FitWidth();
                                    row.Spacing(10);
                                });

                                column.Item().Text("BALANCE SHEET").FontSize(14).SemiBold().AlignCenter();
                                column.Item().Text($"As Of {monthDate:MMM yyyy}").SemiBold().AlignCenter();
                            });

                        #endregion

                        #region -- Content

                        page.Content().PaddingTop(10).Table(table =>
                        {
                            #region -- Columns Definition

                                table.ColumnsDefinition(columns =>
                                {
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.RelativeColumn();
                                    columns.ConstantColumn(100);
                                });

                            #endregion

                            #region -- Table Header

                                table.Header(header =>
                                {
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L1").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L2").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L3").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L4").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).BorderTop(0.5f).BorderLeft(0.5f).BorderBottom(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L5").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).BorderTop(0.5f).BorderRight(0.5f);
                                });

                            #endregion

                            #region -- Loop to Show Records

                                 decimal totalAsset = 0;
                                 decimal totalLiabilitiesAndEquity = 0;

                                foreach (var record in chartOfAccounts.Where(a => a.IsMain).OrderBy(a => a.AccountNumber))
                                {
                                    decimal grandTotal = 0;

                                    table.Cell().ColumnSpan(6).Border(0.5f).Padding(3).Text(record.AccountName);

                                    foreach (var levelTwo in record.Children.OrderBy(l => l.AccountNumber))
                                    {
                                        decimal subTotal = 0;
                                        table.Cell().BorderLeft(0.5f).BorderBottom(0.5f);
                                        table.Cell().ColumnSpan(5).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelTwo.AccountName);

                                        foreach (var levelThree in levelTwo.Children.OrderBy(l => l.AccountNumber))
                                        {
                                            table.Cell().ColumnSpan(2).BorderLeft(0.5f).BorderBottom(0.5f);
                                            table.Cell().ColumnSpan(4).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelThree.AccountName);

                                            foreach (var levelFour in levelThree.Children.OrderBy(l => l.AccountNumber))
                                            {
                                                if (levelFour.AccountName.Contains("Retained Earnings"))
                                                {
                                                    table.Cell().ColumnSpan(3).BorderLeft(0.5f).BorderBottom(0.5f);
                                                    table.Cell().ColumnSpan(2).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Retained Earnings Beg");
                                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.BeginningBalance != 0 ? nibitForThePeriod.BeginningBalance < 0 ? $"({Math.Abs(nibitForThePeriod.BeginningBalance).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.BeginningBalance.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.BeginningBalance < 0 ? Colors.Red.Medium : Colors.Black);

                                                    table.Cell().ColumnSpan(3).BorderLeft(0.5f).BorderBottom(0.5f);
                                                    table.Cell().ColumnSpan(2).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Net Income for the Period");
                                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.NetIncome != 0 ? nibitForThePeriod.NetIncome < 0 ? $"({Math.Abs(nibitForThePeriod.NetIncome).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.NetIncome.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.NetIncome < 0 ? Colors.Red.Medium : Colors.Black);
                                                    continue;

                                                }

                                                if (levelFour.AccountName.Contains("Prior Period"))
                                                {
                                                    table.Cell().ColumnSpan(3).BorderLeft(0.5f).BorderBottom(0.5f);
                                                    table.Cell().ColumnSpan(2).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelFour.AccountName);
                                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.PriorPeriodAdjustment != 0 ? nibitForThePeriod.PriorPeriodAdjustment < 0 ? $"({Math.Abs(nibitForThePeriod.PriorPeriodAdjustment).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.PriorPeriodAdjustment.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.PriorPeriodAdjustment < 0 ? Colors.Red.Medium : Colors.Black);

                                                    table.Cell().BorderLeft(0.5f).BorderBottom(0.5f);
                                                    table.Cell().ColumnSpan(4).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Retained Earnings End");
                                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.EndingBalance != 0 ? nibitForThePeriod.EndingBalance < 0 ? $"({Math.Abs(nibitForThePeriod.EndingBalance).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.EndingBalance.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.EndingBalance < 0 ? Colors.Red.Medium : Colors.Black);

                                                    subTotal += nibitForThePeriod.EndingBalance;

                                                    continue;
                                                }

                                                table.Cell().ColumnSpan(3).BorderLeft(0.5f).BorderBottom(0.5f);
                                                table.Cell().ColumnSpan(2).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelFour.AccountName);
                                                var levelFourBalance = generalLedgers
                                                    .Where(gl => gl.AccountNo == levelFour.AccountNumber)
                                                    .Sum(gl => gl.Account.NormalBalance == nameof(NormalBalance.Debit)
                                                        ? gl.Debit - gl.Credit
                                                        : gl.Credit - gl.Debit);
                                                table.Cell().Border(0.5f).Padding(3).AlignRight().Text(levelFourBalance != 0 ? levelFourBalance < 0 ? $"({Math.Abs(levelFourBalance).ToString(SD.Two_Decimal_Format)})" : levelFourBalance.ToString(SD.Two_Decimal_Format) : null).FontColor(levelFourBalance < 0 ? Colors.Red.Medium : Colors.Black);
                                                subTotal += NetToParent(levelFour, levelTwo, levelFourBalance);

                                                foreach (var levelFive in levelFour.Children.OrderBy(l => l.AccountNumber))
                                                {
                                                    table.Cell().ColumnSpan(4).BorderLeft(0.5f).BorderBottom(0.5f);
                                                    table.Cell().BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text(levelFive.AccountName);
                                                    var levelFiveBalance = generalLedgers
                                                        .Where(gl => gl.AccountNo == levelFive.AccountNumber)
                                                        .Sum(gl => gl.Account.NormalBalance == nameof(NormalBalance.Debit)
                                                            ? gl.Debit - gl.Credit
                                                            : gl.Credit - gl.Debit);
                                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(levelFiveBalance != 0 ? levelFiveBalance < 0 ? $"({Math.Abs(levelFiveBalance).ToString(SD.Two_Decimal_Format)})" : levelFiveBalance.ToString(SD.Two_Decimal_Format) : null).FontColor(levelFiveBalance < 0 ? Colors.Red.Medium : Colors.Black);
                                                    subTotal += NetToParent(levelFive, levelTwo, levelFiveBalance);
                                                }
                                            }
                                        }

                                        if (levelTwo.AccountName.Contains("Retained Earnings") ||
                                            levelTwo.AccountName.Contains("Prior Period"))
                                        {
                                            grandTotal += subTotal;
                                            continue;
                                        }

                                        table.Cell().BorderLeft(0.5f).BorderBottom(0.5f);
                                        table.Cell().ColumnSpan(4).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text($"TOTAL {levelTwo.AccountName.ToUpper()}").SemiBold();

                                        table.Cell().Border(0.5f).Padding(3).AlignRight().Text(subTotal != 0 ? subTotal < 0 ? $"({Math.Abs(subTotal).ToString(SD.Two_Decimal_Format)})" : subTotal.ToString(SD.Two_Decimal_Format) : null).FontColor(subTotal < 0 ? Colors.Red.Medium : Colors.Black).SemiBold();
                                        grandTotal += NetToParent(levelTwo, record, subTotal);
                                    }

                                    table.Cell().ColumnSpan(5).Border(0.5f).Padding(3).Text($"TOTAL {record.AccountName.ToUpper()}").Bold();

                                    table.Cell().Border(0.5f).Padding(3).AlignRight().Text(grandTotal != 0 ? grandTotal < 0 ? $"({Math.Abs(grandTotal).ToString(SD.Two_Decimal_Format)})" : grandTotal.ToString(SD.Two_Decimal_Format) : null).Bold();

                                    if (record.AccountType == "Asset")
                                    {
                                        totalAsset += grandTotal;
                                    }
                                    else
                                    {
                                        totalLiabilitiesAndEquity += grandTotal;
                                    }

                                }

                                table.Cell().ColumnSpan(6).Border(0.5f).Text("");
                                table.Cell().ColumnSpan(5).Border(0.5f).Padding(3).Text("TOTAL LIABILITIES AND EQUITY").Bold();
                                table.Cell().Border(0.5f).Padding(3).AlignRight().Text(totalLiabilitiesAndEquity.ToString(SD.Two_Decimal_Format)).Bold();
                                var difference = totalLiabilitiesAndEquity - totalAsset;
                                table.Cell().ColumnSpan(6).Border(0.5f).Padding(3).AlignRight().Text(difference != 0 ? difference < 0 ? $"({Math.Abs(difference).ToString(SD.Two_Decimal_Format)})" : difference.ToString(SD.Two_Decimal_Format) : null).FontColor(difference < 0 ? Colors.Red.Medium : Colors.Black).Bold();

                            #endregion

                        });

                        #endregion

                        #region -- Footer

                        page.Footer().AlignRight().Text(x =>
                        {
                            x.Span("Page ");
                            x.CurrentPageNumber();
                            x.Span(" of ");
                            x.TotalPages();
                        });

                        #endregion
                    });
                });

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate balance sheet report quest pdf", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var pdfBytes = document.GeneratePdf();
                return File(pdfBytes, "application/pdf");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate balance sheet report quest pdf. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(BalanceSheetReport));
            }
        }

        #endregion

        #region -- Generate Balance Sheet --

        public async Task<IActionResult> BalanceSheetReport(DateOnly monthDate, CancellationToken cancellationToken)
        {
            try
            {
                if (monthDate == default)
                {
                    return BadRequest();
                }

                var firstDayOfMonth = new DateOnly(monthDate.Year, monthDate.Month, 1);
                var lastDayOfMonth = firstDayOfMonth.AddMonths(1).AddDays(-1);

                var accountBalances = await _unitOfWork.FilprideReport
                    .GetBalanceSheetAccountBalancesAsync(lastDayOfMonth, cancellationToken);

                var chartOfAccounts = await _dbContext.FilprideChartOfAccounts
                    .IgnoreQueryFilters()
                    .Include(coa => coa.Children)
                    .Where(coa => coa.FinancialStatementType == nameof(FinancialStatementType.BalanceSheet))
                    .OrderBy(coa => coa.AccountNumber)
                    .ToListAsync(cancellationToken);

                var nibitForThePeriod = await _dbContext.FilprideMonthlyNibits
                    .FirstOrDefaultAsync(m => m.Year == monthDate.Year &&
                                              m.Month == monthDate.Month, cancellationToken);

                if (accountBalances.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(BalanceSheetReport));
                }

                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("Balance Sheet Report");
                var currencyFormat = "#,##0.00_);[Red](#,##0.00)";
                worksheet.View.FreezePanes(5, 1);
                var row = 1;

                #region == Column Header ==

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                    range.Value = _brandingOptions.LegalName;
                    range.Style.Font.Bold = true;
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                var imagePath = _documentLogoPath;
                var imageFile = new FileInfo(imagePath);

                if (imageFile.Exists)
                {
                    var picture = await worksheet.Drawings.AddPictureAsync(Guid.NewGuid().ToString(), imageFile);
                    picture.SetPosition(1, 15, 4, 10);
                    picture.SetSize(330, 75);
                }

                worksheet.Row(row).Height = 80;

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                    range.Value = "BALANCE SHEET";
                    range.Style.Font.Bold = true;
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                    range.Value = "As of " + monthDate.ToString("MMM yyyy");
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                    range.Value = $"Date and Time Generated: {DateTimeHelper.GetCurrentPhilippineTime()}";
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                if (nibitForThePeriod is null)
                {
                    AddCloseNote(worksheet.Cells[row, 1, row, 6],
                        "Retained earnings figures are unavailable until month-end close. Equity totals are incomplete.");
                }

                row += 2;
                worksheet.Cells[row, 1].Value = "L1";
                worksheet.Cells[row, 2].Value = "L2";
                worksheet.Cells[row, 3].Value = "L3";
                worksheet.Cells[row, 4].Value = "L4";
                worksheet.Cells[row, 5].Value = "L5";

                worksheet.Cells[row, 1, row, 5].Style.Font.Bold = true;

                row++;

                #endregion

                decimal totalAsset = 0;
                decimal totalLiabilitiesAndEquity = 0;

                foreach (var account in chartOfAccounts.Where(a => a.IsMain).OrderBy(a => a.AccountNumber))
                {
                    decimal grandTotal = 0;

                    worksheet.Cells[row, 1].Value = account.AccountName;
                    row++;

                    foreach (var levelTwo in account.Children.OrderBy(l => l.AccountNumber))
                    {
                        decimal subTotal = 0;
                        worksheet.Cells[row, 2].Value = levelTwo.AccountName;
                        row++;

                        foreach (var levelThree in levelTwo.Children.OrderBy(l => l.AccountNumber))
                        {
                            worksheet.Cells[row, 3].Value = levelThree.AccountName;
                            row++;

                            foreach (var levelFour in levelThree.Children.OrderBy(l => l.AccountNumber))
                            {
                                if (levelFour.AccountName.Contains("Retained Earnings"))
                                {
                                    worksheet.Cells[row, 4].Value = "Retained Earnings Beg";
                                    worksheet.Cells[row, 6].Value = nibitForThePeriod?.BeginningBalance != 0
                                        ? nibitForThePeriod?.BeginningBalance
                                        : null;
                                    row++;

                                    worksheet.Cells[row, 4].Value = "Net Income for the Period";
                                    worksheet.Cells[row, 6].Value = nibitForThePeriod?.NetIncome != 0
                                        ? nibitForThePeriod?.NetIncome
                                        : null;

                                    row++;
                                    continue;

                                }

                                if (levelFour.AccountName.Contains("Prior Period"))
                                {
                                    worksheet.Cells[row, 4].Value = levelFour.AccountName;
                                    worksheet.Cells[row, 6].Value = nibitForThePeriod?.PriorPeriodAdjustment != 0
                                        ? nibitForThePeriod?.PriorPeriodAdjustment
                                        : null;
                                    row++;

                                    worksheet.Cells[row, 2].Value = "Retained Earnings End";
                                    worksheet.Cells[row, 6].Value = nibitForThePeriod?.EndingBalance != 0
                                        ? nibitForThePeriod?.EndingBalance
                                        : null;

                                    subTotal += nibitForThePeriod?.EndingBalance ?? 0m;
                                    row++;

                                    continue;
                                }

                                worksheet.Cells[row, 4].Value = levelFour.AccountName;
                                var levelFourBalance = accountBalances.GetValueOrDefault(levelFour.AccountNumber);
                                worksheet.Cells[row, 6].Value = levelFourBalance != 0 ? levelFourBalance : null;
                                subTotal += NetToParent(levelFour, levelTwo, levelFourBalance);
                                row++;

                                foreach (var levelFive in levelFour.Children.OrderBy(l => l.AccountNumber))
                                {
                                    worksheet.Cells[row, 5].Value = levelFive.AccountName;
                                    var levelFiveBalance = accountBalances.GetValueOrDefault(levelFive.AccountNumber);
                                    worksheet.Cells[row, 6].Value = levelFiveBalance != 0 ? levelFiveBalance : null;
                                    subTotal += NetToParent(levelFive, levelTwo, levelFiveBalance);
                                    row++;
                                }
                            }
                        }

                        if (levelTwo.AccountName.Contains("Retained Earnings") ||
                            levelTwo.AccountName.Contains("Prior Period"))
                        {
                            grandTotal += subTotal;
                            continue;
                        }

                        worksheet.Cells[row, 2].Value = $"TOTAL {levelTwo.AccountName.ToUpper()}";
                        worksheet.Cells[row, 2].Style.Font.Bold = true;

                        worksheet.Cells[row, 6].Value = subTotal != 0 ? subTotal : null;
                        worksheet.Cells[row, 6].Style.Font.Bold = true;
                        worksheet.Cells[row, 6].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        worksheet.Cells[row, 6].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                        grandTotal += NetToParent(levelTwo, account, subTotal);
                        row++;
                    }

                    worksheet.Cells[row, 1].Value = $"TOTAL {account.AccountName.ToUpper()}";
                    worksheet.Cells[row, 1].Style.Font.Bold = true;

                    worksheet.Cells[row, 6].Value = grandTotal != 0 ? grandTotal : null;
                    worksheet.Cells[row, 6].Style.Font.Bold = true;
                    worksheet.Cells[row, 6].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    worksheet.Cells[row, 6].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                    row++;

                    if (account.AccountType == "Asset")
                    {
                        totalAsset += grandTotal;
                    }
                    else
                    {
                        totalLiabilitiesAndEquity += grandTotal;
                    }

                }

                worksheet.Cells[row + 1, 1].Value = "TOTAL LIABILITIES AND EQUITY";
                worksheet.Cells[row + 1, 6].Value = totalLiabilitiesAndEquity;
                var difference = totalLiabilitiesAndEquity - totalAsset;
                worksheet.Cells[row + 3, 6].Value = difference != 0 ? difference : null;

                worksheet.Cells[row + 1, 1].Style.Font.Bold = true;
                worksheet.Cells[row + 1, 6].Style.Font.Bold = true;
                worksheet.Cells[row + 1, 6].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                worksheet.Cells[row + 1, 6].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;

                worksheet.Cells["F"].Style.Numberformat.Format = currencyFormat;

                worksheet.Cells.AutoFitColumns();
                for (var i = 1; i <= 4; i++)
                {
                    worksheet.Column(i).Width = 4.5;
                }
                worksheet.Column(5).Width = 50;

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Balance Sheet Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate balance sheet report excel file");
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(BalanceSheetReport));
            }
        }

        #endregion

        [HttpGet]
        public IActionResult StatementOfRetainedEarningsReport()
        {
            return View();
        }

        #region -- Generated SRE Report as Quest PDF

        public async Task<IActionResult> GenerateStatementOfRetainedEarningsReport(DateOnly monthDate, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                TempData["info"] = "The submitted information is invalid.";
                return RedirectToAction(nameof(StatementOfRetainedEarningsReport));
            }

            try
            {
                if (monthDate == default)
                {
                    return BadRequest();
                }

                var nibitForThePeriod = await _dbContext.FilprideMonthlyNibits
                    .FirstOrDefaultAsync(m => m.Year == monthDate.Year &&
                                              m.Month == monthDate.Month, cancellationToken);

                if (nibitForThePeriod == null)
                {
                    TempData["info"] = "NIBIT For The Period not found. Contact MIS-Enterprise.";
                    return RedirectToAction(nameof(StatementOfRetainedEarningsReport));
                }

                var document = Document.Create(container =>
                {
                    container.Page(page =>
                    {
                        #region -- Page Setup

                            page.Size(PageSizes.Letter.Portrait());
                            page.Margin(20);
                            page.DefaultTextStyle(x => x.FontSize(10).FontFamily("Lato"));

                        #endregion

                        #region -- Header

                            var imgFilprideLogoPath = _documentLogoPath;

                            page.Header().Height(140).Column(column =>
                            {
                                column.Item().Text(_brandingOptions.LegalName).FontSize(16).SemiBold().AlignCenter();

                                column.Item().AlignCenter().Row(row =>
                                {
                                    row.Spacing(10);
                                    row.ConstantItem(150).Height(45)
                                        .Image(QuestPDF.Infrastructure.Image.FromFile(imgFilprideLogoPath)).FitHeight().FitWidth();
                                    row.Spacing(10);
                                });

                                column.Item().Text("STATEMENT OF RETAINED EARNINGS").FontSize(14).SemiBold().AlignCenter();
                                column.Item().Text($"As Of {monthDate.ToString(SD.Date_Format)}").SemiBold().AlignCenter();
                            });

                        #endregion

                        #region -- Content

                        page.Content().PaddingTop(10).Table(table =>
                        {
                            #region -- Columns Definition

                                table.ColumnsDefinition(columns =>
                                {
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.ConstantColumn(20);
                                    columns.RelativeColumn();
                                    columns.ConstantColumn(100);
                                });

                            #endregion

                            #region -- Table Header

                                table.Header(header =>
                                {
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L1").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L2").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L3").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).Border(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L4").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).BorderTop(0.5f).BorderLeft(0.5f).BorderBottom(0.5f).Padding(3).AlignCenter().AlignMiddle().Text("L5").SemiBold();
                                    header.Cell().Background(Colors.Grey.Lighten1).BorderTop(0.5f).BorderRight(0.5f);
                                });

                            #endregion

                            #region -- Show Records

                                 table.Cell().BorderLeft(0.5f).BorderBottom(0.5f);
                                 table.Cell().ColumnSpan(5).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Retained Earnings").SemiBold();

                                 table.Cell().ColumnSpan(2).BorderLeft(0.5f).BorderBottom(0.5f);
                                 table.Cell().ColumnSpan(4).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Retained Earnings");

                                 table.Cell().ColumnSpan(3).BorderLeft(0.5f).BorderBottom(0.5f);
                                 table.Cell().ColumnSpan(2).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Retained Earnings Beg");
                                 table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.BeginningBalance != 0 ? nibitForThePeriod.BeginningBalance < 0 ? $"({Math.Abs(nibitForThePeriod.BeginningBalance).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.BeginningBalance.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.BeginningBalance < 0 ? Colors.Red.Medium : Colors.Black);

                                 table.Cell().ColumnSpan(3).BorderLeft(0.5f).BorderBottom(0.5f);
                                 table.Cell().ColumnSpan(2).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Net Income for the Period");
                                 table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.NetIncome != 0 ? nibitForThePeriod.NetIncome < 0 ? $"({Math.Abs(nibitForThePeriod.NetIncome).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.NetIncome.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.NetIncome < 0 ? Colors.Red.Medium : Colors.Black);

                                 table.Cell().BorderLeft(0.5f).BorderBottom(0.5f);
                                 table.Cell().ColumnSpan(5).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Prior Period Adjustment").SemiBold();

                                 table.Cell().ColumnSpan(2).BorderLeft(0.5f).BorderBottom(0.5f);
                                 table.Cell().ColumnSpan(4).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Prior Period Adjustment");

                                 table.Cell().ColumnSpan(3).BorderLeft(0.5f).BorderBottom(0.5f);
                                 table.Cell().ColumnSpan(2).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Prior Period Adjustment");
                                 table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.PriorPeriodAdjustment != 0 ? nibitForThePeriod.PriorPeriodAdjustment < 0 ? $"({Math.Abs(nibitForThePeriod.PriorPeriodAdjustment).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.PriorPeriodAdjustment.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.PriorPeriodAdjustment < 0 ? Colors.Red.Medium : Colors.Black);

                                 table.Cell().BorderLeft(0.5f).BorderBottom(0.5f);
                                 table.Cell().ColumnSpan(4).BorderTop(0.5f).BorderRight(0.5f).BorderBottom(0.5f).Padding(3).Text("Retained Earnings End").SemiBold();
                                 table.Cell().Border(0.5f).Padding(3).AlignRight().Text(nibitForThePeriod.EndingBalance != 0 ? nibitForThePeriod.EndingBalance < 0 ? $"({Math.Abs(nibitForThePeriod.EndingBalance).ToString(SD.Two_Decimal_Format)})" : nibitForThePeriod.EndingBalance.ToString(SD.Two_Decimal_Format) : null).FontColor(nibitForThePeriod.EndingBalance < 0 ? Colors.Red.Medium : Colors.Black);

                            #endregion

                        });

                        #endregion

                        #region -- Footer

                        page.Footer().AlignRight().Text(x =>
                        {
                            x.Span("Page ");
                            x.CurrentPageNumber();
                            x.Span(" of ");
                            x.TotalPages();
                        });

                        #endregion
                    });
                });

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate statement of retained earnings report quest pdf", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var pdfBytes = document.GeneratePdf();
                return File(pdfBytes, "application/pdf");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate statement of retained earnings report quest pdf. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(StatementOfRetainedEarningsReport));
            }
        }

        #endregion

        #region -- Generate SRE Report as Excel File --

        public async Task<IActionResult> StatementOfRetainedEarningsReport(DateOnly monthDate, CancellationToken cancellationToken)
        {
            try
            {
                if (monthDate == default)
                {
                    return BadRequest();
                }

                var nibitForThePeriod = await _dbContext.FilprideMonthlyNibits
                    .FirstOrDefaultAsync(m => m.Year == monthDate.Year &&
                                              m.Month == monthDate.Month, cancellationToken);

                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("SRE Report");
                var currencyFormat = "#,##0.00_);[Red](#,##0.00)";
                worksheet.View.FreezePanes(5, 1);
                var row = 1;

                #region == Column Header ==

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                    range.Value = _brandingOptions.LegalName;
                    range.Style.Font.Bold = true;
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                var imagePath = _documentLogoPath;
                var imageFile = new FileInfo(imagePath);

                if (imageFile.Exists)
                {
                    var picture = await worksheet.Drawings.AddPictureAsync(Guid.NewGuid().ToString(), imageFile);
                    picture.SetPosition(1, 15, 4, 10);
                    picture.SetSize(330, 75);
                }

                worksheet.Row(row).Height = 80;

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                    range.Value = "STATEMENT OF RETAINED EARNINGS";
                    range.Style.Font.Bold = true;
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                    range.Value = "As of " + monthDate.ToString("MMM dd, yyyy");
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                using (var range = worksheet.Cells[row, 1, row, 6])
                {
                    range.Merge = true;
                    range.Value = $"Date and Time Generated: {DateTimeHelper.GetCurrentPhilippineTime()}";
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                }
                row++;

                if (nibitForThePeriod is null)
                {
                    AddCloseNote(worksheet.Cells[row, 1, row, 6],
                        "Retained earnings amounts are unavailable until the selected month is closed.");
                }

                row += 2;
                worksheet.Cells[row, 1].Value = "L1";
                worksheet.Cells[row, 2].Value = "L2";
                worksheet.Cells[row, 3].Value = "L3";
                worksheet.Cells[row, 4].Value = "L4";
                worksheet.Cells[row, 5].Value = "L5";

                worksheet.Cells[row, 1, row, 5].Style.Font.Bold = true;

                #endregion

                worksheet.Cells[8, 2].Value = "Retained Earnings";
                worksheet.Cells[8, 2].Style.Font.Bold = true;

                worksheet.Cells[9, 3].Value = "Retained Earnings";

                worksheet.Cells[10, 4].Value = "Retained Earnings Beg";
                worksheet.Cells[10, 6].Value = nibitForThePeriod?.BeginningBalance != 0 ? nibitForThePeriod?.BeginningBalance : null;
                worksheet.Cells[10, 6].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                worksheet.Cells[10, 6].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;

                worksheet.Cells[11, 4].Value = "Net Income for the Period";
                worksheet.Cells[11, 6].Value = nibitForThePeriod?.NetIncome != 0 ? nibitForThePeriod?.NetIncome : null;
                worksheet.Cells[11, 6].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                worksheet.Cells[11, 6].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;

                worksheet.Cells[12, 2].Value = "Prior Period Adjustment";
                worksheet.Cells[12, 2].Style.Font.Bold = true;

                worksheet.Cells[13, 3].Value = "Prior Period Adjustment";

                worksheet.Cells[14, 4].Value = "Prior Period Adjustment";
                worksheet.Cells[14, 6].Value = nibitForThePeriod?.PriorPeriodAdjustment != 0 ? nibitForThePeriod?.PriorPeriodAdjustment : null;
                worksheet.Cells[14, 6].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                worksheet.Cells[14, 6].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;

                worksheet.Cells[15, 2].Value = "Retained Earnings End";
                worksheet.Cells[15, 2].Style.Font.Bold = true;
                worksheet.Cells[15, 6].Value = nibitForThePeriod?.EndingBalance != 0 ? nibitForThePeriod?.EndingBalance : null;
                worksheet.Cells[15, 6].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                worksheet.Cells[15, 6].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;

                worksheet.Cells["F"].Style.Font.Bold = true;
                worksheet.Cells["F"].Style.Numberformat.Format = currencyFormat;

                worksheet.Cells.AutoFitColumns();
                for (var i = 1; i <= 4; i++)
                {
                    worksheet.Column(i).Width = 4.5;
                }
                worksheet.Column(5).Width = 50;

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate statement of retained earnings report excel file", "Financial Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"SRE Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate statement of retained Earnings report excel file");
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(StatementOfRetainedEarningsReport));
            }
        }

        #endregion

    }
}
