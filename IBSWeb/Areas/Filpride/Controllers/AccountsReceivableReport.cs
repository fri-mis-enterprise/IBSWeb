using System.Drawing;
using System.Linq.Expressions;
using System.Security.Claims;
using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models.Enums;
using IBS.Models.Filpride.AccountsReceivable;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.Integrated;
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
using Color = System.Drawing.Color;

namespace IBSWeb.Areas.Filpride.Controllers
{
    [Area(nameof(Filpride))]
    [Authorize]
    public class AccountsReceivableReport : Controller
    {
        private readonly BrandingOptions _brandingOptions;

        private sealed class SummaryMetric
        {
            public decimal Quantity { get; set; }
            public decimal NetOfSales { get; set; }
        }

        private readonly ApplicationDbContext _dbContext;

        private readonly UserManager<ApplicationUser> _userManager;

        private readonly IUnitOfWork _unitOfWork;

        private readonly string _documentLogoPath;

        private readonly ILogger<GeneralLedgerReportController> _logger;

        public AccountsReceivableReport(ApplicationDbContext dbContext, UserManager<ApplicationUser> userManager, IUnitOfWork unitOfWork, IWebHostEnvironment webHostEnvironment, ILogger<GeneralLedgerReportController> logger,
            IOptions<BrandingOptions> brandingOptions)
        {
            _brandingOptions = brandingOptions.Value;
            _dbContext = dbContext;
            _userManager = userManager;
            _unitOfWork = unitOfWork;
            _logger = logger;
            _documentLogoPath = Path.Combine(webHostEnvironment.WebRootPath, brandingOptions.Value.DocumentLogoPath.TrimStart('/', '\\'));
        }

        private string GetUserFullName()
        {
            return User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value
                   ?? User.Identity?.Name!;
        }

        private static string NormalizeStatusFilter(string? statusFilter) => statusFilter switch
        {
            "All" => "All",
            "InvalidOnly" => "InvalidOnly",
            _ => "ValidOnly"
        };

        private static string GetStatusFilterLabel(string statusFilter) => statusFilter switch
        {
            "All" => "All (Include Voided)",
            "InvalidOnly" => "Voided Only",
            _ => "Valid Only (Exclude Voided)"
        };

        private static decimal RoundToFour(decimal value) => DecimalRoundingHelper.RoundToFour(value);

        private static decimal DivideOrZero(decimal dividend, decimal divisor) => DecimalRoundingHelper.DivideOrZero(dividend, divisor);

        private static decimal NetOfVatOrZero(decimal grossAmount) => DecimalRoundingHelper.ComputeNetOfVat(grossAmount);

        private static decimal VatAmountOrZero(decimal netOfVatAmount) => DecimalRoundingHelper.ComputeVatAmount(netOfVatAmount);

        private static decimal EwtAmountOrZero(decimal netOfVatAmount, decimal percent) => DecimalRoundingHelper.ComputeEwtAmount(netOfVatAmount, percent);

        private static decimal ComputeAverageSellingPrice(decimal netOfSales, decimal quantity)
        {
            return netOfSales != 0m || quantity != 0m
                ? DivideOrZero(netOfSales, quantity)
                : 0m;
        }

        private static List<string> GetOrderedProductNames<T>(IEnumerable<T> records, Func<T, string?> selector)
        {
            return records
                .Select(selector)
                .Where(productName => !string.IsNullOrWhiteSpace(productName))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(productName => productName, StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();
        }

        private static decimal SumQuantityByProduct<T>(IEnumerable<T> records, string productName, Func<T, string?> selector, Func<T, decimal> quantitySelector)
        {
            return records
                .Where(record => string.Equals(selector(record), productName, StringComparison.OrdinalIgnoreCase))
                .Sum(quantitySelector);
        }

        private static decimal SumAmountByProduct<T>(IEnumerable<T> records, string productName, Func<T, string?> selector, Func<T, decimal> amountSelector)
        {
            return records
                .Where(record => string.Equals(selector(record), productName, StringComparison.OrdinalIgnoreCase))
                .Sum(amountSelector);
        }

        private static Dictionary<string, SummaryMetric> CreateSummaryMetricMap(IEnumerable<string> keys)
        {
            return keys.ToDictionary(
                key => key,
                _ => new SummaryMetric(),
                StringComparer.OrdinalIgnoreCase);
        }

        [HttpGet]
        public IActionResult COSUnservedVolume()
        {
            return View();
        }

        #region -- Generate COS Unserved Volume as Excel File --

        public async Task<IActionResult> GenerateCOSUnservedVolumeToExcel(ViewModelBook model, CancellationToken cancellationToken)
        {
            ViewBag.DateFrom = model.DateFrom.ToString("MMMM dd, yyyy");
            ViewBag.DateTo = model.DateTo.ToString("MMMM dd, yyyy");

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "Please input date from";
                return RedirectToAction(nameof(COSUnservedVolume));
            }

            try
            {
                var cosSummary = await _unitOfWork.FilprideReport.GetCosUnservedVolume(model.DateFrom, model.DateTo);

                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("COS Unserved Volume");

                // Setting header
                worksheet.Cells["A1"].Value = "SUMMARY OF BOOKED SALES";
                worksheet.Cells["A2:B2"].Value = $"{ViewBag.DateFrom} - {ViewBag.DateTo}";
                worksheet.Cells["A2:B2"].Merge = true;
                worksheet.Cells["A1:N1"].Merge = true;
                worksheet.Cells["A1:N1"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                worksheet.Cells["A1:N1"].Style.Font.Bold = true;
                worksheet.Cells["A3:B3"].Value = $"Date and Time Generated: {DateTimeHelper.GetCurrentPhilippineTime()}";
                worksheet.Cells["A3:B3"].Merge = true;

                // Define table headers
                var headers = new[]
                {
                    "COS Date", "Customer", "Branch", "Product", "P.O. No.",
                    "COS No.", "Price", "Freight", "Unserved Volume", "Amount", "COS Status",
                    "Exp of COS", "Commissionee", "Commission Rate"
                };

                for (int i = 0; i < headers.Length; i++)
                {
                    worksheet.Cells[4, i + 1].Value = headers[i];
                    worksheet.Cells[4, i + 1].Style.Fill.PatternType = ExcelFillStyle.Solid;
                    worksheet.Cells[4, i + 1].Style.Fill.BackgroundColor.SetColor(ColorTranslator.FromHtml("#9966ff"));
                    worksheet.Cells[4, i + 1].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    worksheet.Cells[4, i + 1].Style.Font.Bold = true;
                }

                // Populate data rows
                int row = 5;
                string currencyFormat = "#,##0.0000";
                string currencyFormatTwoDecimal = "#,##0.00";

                var totalUnservedVolume = 0m;
                var totalAmount = 0m;

                foreach (var item in cosSummary)
                {
                    var unservedVolume = item.Quantity - item.DeliveredQuantity;

                    worksheet.Cells[row, 1].Value = item.Date;
                    worksheet.Cells[row, 2].Value = item.CustomerName;
                    worksheet.Cells[row, 3].Value = item.Branch;
                    worksheet.Cells[row, 4].Value = item.ProductName;
                    worksheet.Cells[row, 5].Value = item.CustomerPoNo;
                    worksheet.Cells[row, 6].Value = item.CustomerOrderSlipNo;
                    worksheet.Cells[row, 7].Value = item.DeliveredPrice;
                    worksheet.Cells[row, 8].Value = item.Freight;
                    worksheet.Cells[row, 9].Value = unservedVolume;
                    worksheet.Cells[row, 10].Value = item.TotalAmount;
                    worksheet.Cells[row, 11].Value = item.Status.ToUpper();
                    worksheet.Cells[row, 12].Value = item.ExpirationDate?.ToString("dd-MMM-yyyy");
                    worksheet.Cells[row, 13].Value = item.CommissioneeName;
                    worksheet.Cells[row, 14].Value = item.CommissionRate;

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 7].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 8].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 14].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    row++;

                    totalUnservedVolume += unservedVolume;
                    totalAmount += item.TotalAmount;
                }

                // Add total row
                worksheet.Cells[row, 8].Value = "TOTAL";
                worksheet.Cells[row, 9].Value = totalUnservedVolume;
                worksheet.Cells[row, 10].Value = totalAmount;
                worksheet.Cells[row, 8, row, 10].Style.Font.Bold = true;
                worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormatTwoDecimal;

                // Auto-fit columns for readability
                worksheet.Cells[worksheet.Dimension.Address].AutoFitColumns();

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate cos unserved volume report excel file", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                // Return as Excel file
                var stream = new MemoryStream();
                await package.SaveAsAsync(stream, cancellationToken);
                stream.Position = 0;
                var fileName = $"COS_Unserved_Volume_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate cos unserved volume report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(COSUnservedVolume));
            }
        }

        #endregion

        [HttpGet]
        public IActionResult DispatchReport()
        {
            return View();
        }

        #region -- Generate Dispatch Report Excel File --
        public async Task<IActionResult> GenerateDispatchReportExcelFile(DispatchReportViewModel viewModel, CancellationToken cancellationToken)
        {
            var isDeliveredDateRange = viewModel.ReportType == "Delivered" && viewModel.ReportMode == "DateRange";

            if (viewModel.DateFrom == default && viewModel.ReportType != "InTransit")
            {
                TempData["warning"] = "Please enter a valid Date From";
                return RedirectToAction(nameof(DispatchReport));
            }

            if (isDeliveredDateRange && viewModel.DateTo == default)
            {
                TempData["warning"] = "Please enter a valid Date To";
                return RedirectToAction(nameof(DispatchReport));
            }

            try
            {

                var currentUser = GetUserFullName();
                var today = DateTimeHelper.GetCurrentPhilippineTime();
                Expression<Func<FilprideDeliveryReceipt, bool>>? filter;
                var dateRangeType = isDeliveredDateRange ? "ByRange" : "AsOf";
                var currencyFormatTwoDecimal = "#,##0.00";

                var statusFilter = NormalizeStatusFilter(viewModel.DRStatusFilter);

                if (viewModel.ReportType == "Delivered")
                {
                    if (dateRangeType == "AsOf")
                    {
                        if (statusFilter == "InvalidOnly")
                        {
                            filter = i => true
                                        && i.DeliveredDate <= viewModel.DateFrom
                                        && (i.Status == nameof(DRStatus.Voided));
                        }
                        else if (statusFilter == "All")
                        {
                            filter = i => true
                                        && i.DeliveredDate <= viewModel.DateFrom
                                        && (i.Status == nameof(DRStatus.Invoiced) || i.Status == nameof(DRStatus.ForInvoicing)
                                            || i.Status == nameof(DRStatus.Voided));
                        }
                        else // ValidOnly
                        {
                            filter = i => true
                                        && i.DeliveredDate <= viewModel.DateFrom
                                        && (i.Status == nameof(DRStatus.Invoiced) || i.Status == nameof(DRStatus.ForInvoicing));
                        }
                    }
                    else
                    {
                        if (statusFilter == "InvalidOnly")
                        {
                            filter = i => true
                                        && i.DeliveredDate >= viewModel.DateFrom
                                        && i.DeliveredDate <= viewModel.DateTo
                                        && (i.Status == nameof(DRStatus.Voided) || i.Status == nameof(DRStatus.Canceled));
                        }
                        else if (statusFilter == "All")
                        {
                            filter = i => true
                                        && i.DeliveredDate >= viewModel.DateFrom
                                        && i.DeliveredDate <= viewModel.DateTo
                                        && (i.Status == nameof(DRStatus.Invoiced) || i.Status == nameof(DRStatus.ForInvoicing)
                                            || i.Status == nameof(DRStatus.Voided) || i.Status == nameof(DRStatus.Canceled));
                        }
                        else // ValidOnly
                        {
                            filter = i => true
                                        && i.DeliveredDate >= viewModel.DateFrom
                                        && i.DeliveredDate <= viewModel.DateTo
                                        && (i.Status == nameof(DRStatus.Invoiced) || i.Status == nameof(DRStatus.ForInvoicing));
                        }
                    }
                }
                else
                {
                    filter = i => true
                        && i.DeliveredDate == null
                        && i.Status == nameof(DRStatus.PendingDelivery);
                }

                var deliveryReceipts = await _unitOfWork.FilprideDeliveryReceipt
                    .GetAllAsync(filter, cancellationToken);

                if (!deliveryReceipts.Any())
                {
                    TempData["info"] = "No record found";
                    return RedirectToAction(nameof(DispatchReport));
                }

                deliveryReceipts = deliveryReceipts.OrderBy(dr => dr.Date);
                var drIds = deliveryReceipts
                    .Select(dr => dr.DeliveryReceiptId)
                    .ToList();
                var receivingReports = await _dbContext.FilprideReceivingReports
                    .Where(rr => rr.DeliveryReceiptId != null
                                && drIds.Contains(rr.DeliveryReceiptId.Value)
                                && rr.Status == nameof(Status.Posted))
                    .GroupBy(rr => rr.DeliveryReceiptId!.Value)
                    .Select(group => new
                    {
                        DeliveryReceiptId = group.Key,
                        ReceivingReportNos = string.Join(", ", group
                            .Select(rr => rr.OldRRNo ?? rr.ReceivingReportNo)
                            .Where(rr => !string.IsNullOrWhiteSpace(rr))
                            .Distinct()),
                        SupplierInvoiceNumbers = string.Join(", ", group
                            .Select(rr => rr.SupplierInvoiceNumber)
                            .Where(si => !string.IsNullOrWhiteSpace(si))
                            .Distinct()),
                        WithdrawalCertificates = string.Join(", ", group
                            .Select(rr => rr.WithdrawalCertificate)
                            .Where(wc => !string.IsNullOrWhiteSpace(wc))
                            .Distinct()),
                        LiftingDate = group.Max(rr => rr.Date),
                        QuantityReceived = group.Sum(rr => rr.QuantityReceived),
                        Amount = group.Sum(rr => rr.Amount)
                    })
                    .ToDictionaryAsync(x => x.DeliveryReceiptId, cancellationToken);

                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("Dispatch Report");

                // Insert image from root directory
                var imagePath = _documentLogoPath;
                var picture = await worksheet.Drawings.AddPictureAsync("CompanyLogo", new FileInfo(imagePath));
                picture.SetPosition(0, 0, 0, 0);
                picture.SetSize(200, 60);

                var mergedCellsA5 = worksheet.Cells["A5:B5"];
                mergedCellsA5.Merge = true;
                mergedCellsA5.Value = "OPERATION - LOGISTICS";

                var mergedCellsA6 = worksheet.Cells["A6:B6"];
                mergedCellsA6.Merge = true;

                mergedCellsA6.Value =
                    viewModel.ReportType == "InTransit"
                        ? $"DISPATCH REPORT AS OF {DateTimeHelper.GetCurrentPhilippineTime():dd MMM, yyyy}"
                        : dateRangeType == "AsOf"
                            ? $"DISPATCH REPORT AS OF {viewModel.DateFrom:dd MMM, yyyy}"
                            : $"DISPATCH REPORT from {viewModel.DateFrom:dd MMM, yyyy} to {viewModel.DateTo:dd MMM, yyyy}";

                var mergedCellsA7 = worksheet.Cells["A7:B7"];
                mergedCellsA7.Merge = true;
                mergedCellsA7.Value = viewModel.ReportType == "Delivered" ? "DELIVERED" : "IN TRANSIT";

                // Add Status Filter label
                worksheet.Cells["A8"].Value = "Status Filter:";
                worksheet.Cells["B8"].Value = GetStatusFilterLabel(statusFilter);

                worksheet.Cells["A8"].Value = "Date and Time Generated: ";
                worksheet.Cells["B8"].Value = DateTimeHelper.GetCurrentPhilippineTime();
                worksheet.Cells["B8"].Style.Numberformat.Format = "mm/dd/yyyy hh:mm:ss AM/PM";
                worksheet.Cells["B8"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;

                // Table headers
                worksheet.Cells["A10"].Value = "DR DATE";
                worksheet.Cells["B10"].Value = "CUSTOMER NAME";
                worksheet.Cells["C10"].Value = "TYPE";
                worksheet.Cells["D10"].Value = "DR NO.";
                worksheet.Cells["E10"].Value = "PRODUCTS";
                worksheet.Cells["F10"].Value = "SELLING PRICE";
                worksheet.Cells["G10"].Value = "QTY.";
                worksheet.Cells["H10"].Value = "PICK-UP POINT";
                worksheet.Cells["I10"].Value = "PO #";
                worksheet.Cells["J10"].Value = "ATL#";
                worksheet.Cells["K10"].Value = "COS NO.";
                worksheet.Cells["L10"].Value = "HAULER NAME";
                worksheet.Cells["M10"].Value = "SUPPLIER";
                worksheet.Cells["N10"].Value = "DELIVERY OPTION";
                worksheet.Cells["O10"].Value = "FREIGHT CHARGE";
                worksheet.Cells["P10"].Value = "ECC";
                worksheet.Cells["Q10"].Value = "TOTAL FREIGHT";

                #region Remove this in the future
                //TODO Remove this in the future
                worksheet.Cells["R10"].Value = "OTC COS No.";
                worksheet.Cells["S10"].Value = "OTC DR No.";
                #endregion

                worksheet.Cells["T10"].Value = "RR NO.";
                worksheet.Cells["U10"].Value = "UNIT COST.";
                worksheet.Cells["V10"].Value = "SUPPLIER'S SI";
                worksheet.Cells["W10"].Value = "SUPPLIER'S WC";

                if (viewModel.ReportType == "Delivered")
                {
                    worksheet.Cells["X10"].Value = "DELIVERED DATE";
                    worksheet.Cells["Y10"].Value = "STATUS";
                }
                else
                {
                    worksheet.Cells["X10"].Value = "LIFTING DATE";
                    worksheet.Cells["Y10"].Value = "LIFTING QUANTITY";
                }
                worksheet.Cells["Z10"].Value = "TOTAL COST";

                // Audit info columns — only for Delivered + All or InvalidOnly
                bool showVoidCancelColumns = viewModel.ReportType == "Delivered" && statusFilter != "ValidOnly";

                if (showVoidCancelColumns)
                {
                    worksheet.Cells["AA10"].Value = "VOIDED BY";
                    worksheet.Cells["AB10"].Value = "VOIDED DATE";
                }

                int currentRow = 11;
                string headerColumn = showVoidCancelColumns ? "AB10" : "Z10";
                int grandTotalColumn = showVoidCancelColumns ? 28 : 26;
                decimal grandSumOfTotalFreightAmount = 0;
                decimal grandTotalQuantity = 0;
                decimal totalLiftedQuantity = 0;
                decimal grandTotalAmount = 0;

                foreach (var dr in deliveryReceipts)
                {
                    var quantity = dr.Quantity;
                    var freightCharge = dr.Freight;
                    var ecc = dr.ECC;
                    var totalFreightAmount = dr.FreightAmount;
                    var totalAmount = dr.TotalAmount;
                    var liftedQuantity = 0m;
                    receivingReports.TryGetValue(dr.DeliveryReceiptId, out var rr);

                    if (viewModel.ReportType == "Delivered" && dateRangeType == "AsOf" &&
                        dr.DeliveredDate != viewModel.DateFrom)
                    {
                        continue;
                    }

                    worksheet.Cells[currentRow, 1].Value = dr.Date;
                    worksheet.Cells[currentRow, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[currentRow, 2].Value = dr.CustomerOrderSlip?.CustomerName;
                    worksheet.Cells[currentRow, 3].Value = dr.CustomerOrderSlip?.CustomerType;
                    worksheet.Cells[currentRow, 4].Value = dr.DeliveryReceiptNo;
                    worksheet.Cells[currentRow, 5].Value = dr.CustomerOrderSlip?.ProductName;
                    worksheet.Cells[currentRow, 6].Value = dr.CustomerOrderSlip?.DeliveredPrice;
                    worksheet.Cells[currentRow, 7].Value = dr.Quantity;
                    worksheet.Cells[currentRow, 8].Value = dr.CustomerOrderSlip?.Depot;
                    worksheet.Cells[currentRow, 9].Value = dr.PurchaseOrder?.PurchaseOrderNo;
                    worksheet.Cells[currentRow, 10].Value = dr.AuthorityToLoadNo;
                    worksheet.Cells[currentRow, 11].Value = dr.CustomerOrderSlip?.CustomerOrderSlipNo;
                    worksheet.Cells[currentRow, 12].Value = dr.Hauler?.SupplierName;
                    worksheet.Cells[currentRow, 13].Value = dr.PurchaseOrder?.SupplierName;
                    worksheet.Cells[currentRow, 14].Value = dr.CustomerOrderSlip?.DeliveryOption;
                    worksheet.Cells[currentRow, 15].Value = freightCharge;
                    worksheet.Cells[currentRow, 16].Value = ecc;
                    worksheet.Cells[currentRow, 17].Value = totalFreightAmount;
                    worksheet.Cells[currentRow, 18].Value = dr.CustomerOrderSlip?.OldCosNo;
                    worksheet.Cells[currentRow, 19].Value = dr.ManualDrNo;
                    worksheet.Cells[currentRow, 20].Value = rr?.ReceivingReportNos;
                    worksheet.Cells[currentRow, 21].Value = rr != null
                        ? DivideOrZero(rr.Amount, rr.QuantityReceived)
                        : 0m;
                    worksheet.Cells[currentRow, 22].Value = rr?.SupplierInvoiceNumbers;
                    worksheet.Cells[currentRow, 23].Value = rr?.WithdrawalCertificates;

                    if (viewModel.ReportType == "Delivered")
                    {
                        worksheet.Cells[currentRow, 24].Value = dr.DeliveredDate;
                        worksheet.Cells[currentRow, 24].Style.Numberformat.Format = "MMM/dd/yyyy";
                        worksheet.Cells[currentRow, 25].Value = dr.Status == nameof(DRStatus.PendingDelivery) ? "IN TRANSIT" : dr.Status.ToUpper();
                    }
                    else
                    {
                        if (dr.HasReceivingReport)
                        {
                            liftedQuantity = rr?.QuantityReceived ?? 0m;
                    worksheet.Cells[currentRow, 24].Value = rr?.LiftingDate;
                            worksheet.Cells[currentRow, 24].Style.Numberformat.Format = "MMM/dd/yyyy";
                            worksheet.Cells[currentRow, 25].Value = liftedQuantity;
                            worksheet.Cells[currentRow, 25].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        }
                    }

                    worksheet.Cells[currentRow, 26].Value = totalAmount;
                    worksheet.Cells[currentRow, 26].Style.Numberformat.Format = currencyFormatTwoDecimal;

                    if (showVoidCancelColumns)
                    {
                        worksheet.Cells[currentRow, 27].Value = dr.VoidedBy;
                        worksheet.Cells[currentRow, 28].Value = dr.VoidedDate;
                        worksheet.Cells[currentRow, 28].Style.Numberformat.Format = "MMM/dd/yyyy";
                    }

                    currentRow++;

                    grandTotalQuantity += quantity;
                    grandSumOfTotalFreightAmount += totalFreightAmount;
                    totalLiftedQuantity += liftedQuantity;
                    grandTotalAmount += totalAmount;
                }

                // Grand Total row
                worksheet.Cells[currentRow, 5].Value = "GRAND TOTAL";

                worksheet.Cells[currentRow, 7].Value = grandTotalQuantity;
                worksheet.Cells[currentRow, 17].Value = grandSumOfTotalFreightAmount;

                if (viewModel.ReportType != "Delivered" && totalLiftedQuantity != 0)
                {
                    worksheet.Cells[currentRow, 25].Value = totalLiftedQuantity;
                    worksheet.Cells[currentRow, 25].Style.Numberformat.Format = currencyFormatTwoDecimal;
                }
                if (grandTotalAmount != 0)
                {
                    worksheet.Cells[currentRow, 26].Value = grandTotalAmount;
                    worksheet.Cells[currentRow, 26].Style.Numberformat.Format = currencyFormatTwoDecimal;
                }

                // Adding borders and bold styling to the total row
                using (var totalRowRange = worksheet.Cells[currentRow, 1, currentRow, grandTotalColumn])
                {
                    totalRowRange.Style.Font.Bold = true;
                    totalRowRange.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    totalRowRange.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                currentRow += 3;
                var startOfSummary = currentRow;

                // Generated by, checked by, received by footer
                worksheet.Cells[currentRow, 1, currentRow, 2].Merge = true;
                worksheet.Cells[currentRow, 1].Value = "Generated by:";
                worksheet.Cells[currentRow, 4].Value = "Noted & Checked by:";
                worksheet.Cells[currentRow, 8].Value = "Received by:";

                currentRow += 1;

                worksheet.Cells[currentRow, 1, currentRow, 2].Merge = true;
                worksheet.Cells[currentRow, 1].Value = currentUser.ToUpper();

                currentRow += 1;

                worksheet.Cells[currentRow, 1, currentRow, 2].Merge = true;
                worksheet.Cells[currentRow, 1].Value = $"Date & Time: {today:MM/dd/yyyy - hh:mm tt}";
                worksheet.Cells[currentRow, 4].Value = "LOGISTICS SUPERVISOR";
                worksheet.Cells[currentRow, 8].Value = "CNC SUPERVISOR";

                // Styling and formatting
                worksheet.Cells["F,O,P,U"].Style.Numberformat.Format = "#,##0.0000";
                worksheet.Cells["G,Q"].Style.Numberformat.Format = "#,##0.00";

                using (var range = worksheet.Cells[$"A10:{headerColumn}"])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Font.Color.SetColor(Color.White);
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(0, 102, 204));
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    range.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                }

                // Summary
                if (dateRangeType == "AsOf" && viewModel.ReportType == "Delivered")
                {
                    var productList = GetOrderedProductNames(
                        deliveryReceipts,
                        dr => dr.CustomerOrderSlip?.ProductName);
                    var summaryHeaderStartColumn = 11;
                    var summaryOverallColumn = summaryHeaderStartColumn + 1;
                    var summaryProductStartColumn = summaryHeaderStartColumn + 2;
                    var summaryEndColumn = summaryProductStartColumn + productList.Count - 1;

                    foreach (var customerType in deliveryReceipts.GroupBy(dr => dr.Customer!.CustomerType))
                    {
                        using (var range = worksheet.Cells[startOfSummary, summaryHeaderStartColumn, startOfSummary, summaryEndColumn])
                        {
                            range.Style.Font.Bold = true;
                            range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        }
                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Value = customerType.Key;
                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(56, 204, 204));
                        worksheet.Cells[startOfSummary, summaryOverallColumn].Value = "TOTAL (VOLUME)";
                        worksheet.Cells[startOfSummary, summaryOverallColumn].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(255, 204, 156));

                        var productHeaderColumn = summaryProductStartColumn;
                        foreach (var productName in productList)
                        {
                            worksheet.Cells[startOfSummary, productHeaderColumn].Value = productName;
                            worksheet.Cells[startOfSummary, productHeaderColumn].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                            productHeaderColumn++;
                        }

                        #region -- totalToday --

                        startOfSummary++;
                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Value = "TOTAL TODAY";
                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Style.Font.Bold = true;

                        var totalToday = customerType.Where(t => t.DeliveredDate == viewModel.DateFrom).Sum(dr => dr.Quantity);
                        worksheet.Cells[startOfSummary, summaryOverallColumn].Value = totalToday != 0 ? totalToday : 0m;
                        worksheet.Cells[startOfSummary, summaryOverallColumn].Style.Numberformat.Format = currencyFormatTwoDecimal;

                        int columnOne = summaryProductStartColumn;
                        foreach (var productName in productList)
                        {
                            var totalProductToday = customerType.Where(x => x.DeliveredDate == viewModel.DateFrom && x.CustomerOrderSlip?.ProductName == productName)
                                .Sum(dr => dr.Quantity);
                            worksheet.Cells[startOfSummary, columnOne].Value = totalProductToday != 0 ? totalProductToday : 0m;
                            worksheet.Cells[startOfSummary, columnOne].Style.Numberformat.Format = currencyFormatTwoDecimal;
                            columnOne++;
                        }

                        #endregion

                        #region -- totalYesterday --

                        startOfSummary++;
                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Value = "CUM. AS OF YESTERDAY";
                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Style.Font.Bold = true;

                        var totalYesterday = customerType.Where(t => t.DeliveredDate < viewModel.DateFrom).Sum(dr => dr.Quantity);
                        worksheet.Cells[startOfSummary, summaryOverallColumn].Value = totalYesterday != 0 ? totalYesterday : 0m;
                        worksheet.Cells[startOfSummary, summaryOverallColumn].Style.Numberformat.Format = currencyFormatTwoDecimal;

                        int columnTwo = summaryProductStartColumn;
                        foreach (var productName in productList)
                        {
                            var totalProductYesterday = customerType.Where(x => x.DeliveredDate < viewModel.DateFrom && x.CustomerOrderSlip?.ProductName == productName).Sum(dr => dr.Quantity);
                            worksheet.Cells[startOfSummary, columnTwo].Value = totalProductYesterday != 0 ? totalProductYesterday : 0m;
                            worksheet.Cells[startOfSummary, columnTwo].Style.Numberformat.Format = currencyFormatTwoDecimal;
                            columnTwo++;
                        }

                        #endregion

                        #region -- Month to date --

                        startOfSummary++;
                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Value = "MONTH TO DATE";
                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Style.Font.Bold = true;

                        var totalMonthToDate = customerType.Sum(dr => dr.Quantity);
                        worksheet.Cells[startOfSummary, summaryOverallColumn].Value = totalMonthToDate != 0 ? totalMonthToDate : 0m;
                        worksheet.Cells[startOfSummary, summaryOverallColumn].Style.Numberformat.Format = currencyFormatTwoDecimal;

                        int columnThree = summaryProductStartColumn;
                        foreach (var productName in productList)
                        {
                            var totalProductMonthToDate = customerType.Where(x => x.CustomerOrderSlip?.ProductName == productName).Sum(dr => dr.Quantity);
                            worksheet.Cells[startOfSummary, columnThree].Value = totalProductMonthToDate != 0 ? totalProductMonthToDate : 0m;
                            worksheet.Cells[startOfSummary, columnThree].Style.Numberformat.Format = currencyFormatTwoDecimal;
                            columnThree++;
                        }

                        #endregion

                        worksheet.Cells[startOfSummary, summaryHeaderStartColumn, startOfSummary, summaryEndColumn].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        startOfSummary += 2;
                    }

                    // All product types
                    using (var range = worksheet.Cells[startOfSummary, summaryHeaderStartColumn, startOfSummary, summaryEndColumn])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    }
                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Value = "ALL";
                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(56, 204, 204));
                    worksheet.Cells[startOfSummary, summaryOverallColumn].Value = "TOTAL (VOLUME)";
                    worksheet.Cells[startOfSummary, summaryOverallColumn].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(255, 204, 156));

                    var overallProductHeaderColumn = summaryProductStartColumn;
                    foreach (var productName in productList)
                    {
                        worksheet.Cells[startOfSummary, overallProductHeaderColumn].Value = productName;
                        worksheet.Cells[startOfSummary, overallProductHeaderColumn].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                        overallProductHeaderColumn++;
                    }

                    #region -- totalToday --

                    startOfSummary++;
                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Value = "TOTAL TODAY";
                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Style.Font.Bold = true;

                    var totalTodayOverAll = deliveryReceipts.Where(t => t.DeliveredDate == viewModel.DateFrom).Sum(dr => dr.Quantity);
                    worksheet.Cells[startOfSummary, summaryOverallColumn].Value = totalTodayOverAll != 0 ? totalTodayOverAll : 0m;
                    worksheet.Cells[startOfSummary, summaryOverallColumn].Style.Numberformat.Format = currencyFormatTwoDecimal;

                    int columnOneOverAll = summaryProductStartColumn;
                    foreach (var productName in productList)
                    {
                        var totalProductToday = deliveryReceipts.Where(x => x.DeliveredDate == viewModel.DateFrom && x.CustomerOrderSlip?.ProductName == productName)
                            .Sum(dr => dr.Quantity);
                        worksheet.Cells[startOfSummary, columnOneOverAll].Value = totalProductToday != 0 ? totalProductToday : 0m;
                        worksheet.Cells[startOfSummary, columnOneOverAll].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        columnOneOverAll++;
                    }

                    #endregion

                    #region -- totalYesterday --

                    startOfSummary++;
                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Value = "CUM. AS OF YESTERDAY";
                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Style.Font.Bold = true;

                    var totalYesterdayOverAll = deliveryReceipts.Where(t => t.DeliveredDate < viewModel.DateFrom).Sum(dr => dr.Quantity);
                    worksheet.Cells[startOfSummary, summaryOverallColumn].Value = totalYesterdayOverAll != 0 ? totalYesterdayOverAll : 0m;
                    worksheet.Cells[startOfSummary, summaryOverallColumn].Style.Numberformat.Format = currencyFormatTwoDecimal;

                    int columnTwoOverAll = summaryProductStartColumn;
                    foreach (var productName in productList)
                    {
                        var totalProductYesterday = deliveryReceipts.Where(x => x.DeliveredDate < viewModel.DateFrom && x.CustomerOrderSlip?.ProductName == productName).Sum(dr => dr.Quantity);
                        worksheet.Cells[startOfSummary, columnTwoOverAll].Value = totalProductYesterday != 0 ? totalProductYesterday : 0m;
                        worksheet.Cells[startOfSummary, columnTwoOverAll].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        columnTwoOverAll++;
                    }

                    #endregion

                    #region -- Month to date --

                    startOfSummary++;
                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Value = "MONTH TO DATE";
                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn].Style.Font.Bold = true;

                    var totalMonthToDateOverAll = deliveryReceipts.Sum(dr => dr.Quantity);
                    worksheet.Cells[startOfSummary, summaryOverallColumn].Value = totalMonthToDateOverAll != 0 ? totalMonthToDateOverAll : 0m;
                    worksheet.Cells[startOfSummary, summaryOverallColumn].Style.Numberformat.Format = currencyFormatTwoDecimal;

                    int columnThreeOverAll = summaryProductStartColumn;
                    foreach (var productName in productList)
                    {
                        var totalProductMonthToDate = deliveryReceipts.Where(x => x.CustomerOrderSlip?.ProductName == productName).Sum(dr => dr.Quantity);
                        worksheet.Cells[startOfSummary, columnThreeOverAll].Value = totalProductMonthToDate != 0 ? totalProductMonthToDate : 0m;
                        worksheet.Cells[startOfSummary, columnThreeOverAll].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        columnThreeOverAll++;
                    }

                    #endregion

                    worksheet.Cells[startOfSummary, summaryHeaderStartColumn, startOfSummary, summaryEndColumn].Style.Border.Top.Style = ExcelBorderStyle.Thin;
                }

                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(10, 1);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate dispatch report excel file", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                // Return Excel file as response
                var stream = new MemoryStream();
                await package.SaveAsAsync(stream, cancellationToken);
                stream.Position = 0;
                var fileName = $"Dispatch_Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate dispatch report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(DispatchReport));
            }
        }

        #endregion

        public async Task<IActionResult> SalesReport()
        {

            ViewModelBook viewmodel = new()
            {
                CommissioneeList = await _unitOfWork.GetFilprideCommissioneeListAsyncById()
            };
            return View(viewmodel);
        }

        #region -- Generated Sales Report as Excel File --

        public async Task<IActionResult> GenerateSalesReportExcelFile(ViewModelBook model, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid)
            {
                TempData["warning"] = "Please input date range";
                return RedirectToAction(nameof(SalesReport));
            }

            try
            {
                var dateFrom = model.DateFrom;
                var dateTo = model.DateTo;
                var extractedBy = GetUserFullName();

                var statusFilter = NormalizeStatusFilter(model.StatusFilter);

                if (dateTo.Month <= 9 && dateTo.Year == 2024)
                {
                    return RedirectToAction(nameof(GenerateSalesInvoiceReportExcelFile),
                        new { dateFrom = model.DateFrom, dateTo = model.DateTo, statusFilter = model.StatusFilter });
                }

                var salesReport = await _unitOfWork.FilprideReport.GetSalesReport(model.DateFrom, model.DateTo, model.Commissionee, statusFilter, cancellationToken);

                if (salesReport.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(SalesReport));
                }
                var totalQuantity = salesReport.Sum(s => s.DeliveryReceipt.Quantity);
                var totalAmount = salesReport.Sum(s => s.DeliveryReceipt.TotalAmount);

                // Create the Excel package
                using var package = new ExcelPackage();
                // Add a new worksheet to the Excel package
                var worksheet = package.Workbook.Worksheets.Add("SalesReport");

                // Set the column headers
                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "SALES REPORT";
                mergedCells.Style.Font.Size = 13;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Status Filter:";
                worksheet.Cells["A6"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = GetStatusFilterLabel(statusFilter);
                worksheet.Cells["B6"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date Delivered";
                worksheet.Cells["B7"].Value = "Customer Name";
                worksheet.Cells["C7"].Value = "Branch";
                worksheet.Cells["D7"].Value = "Segment";
                worksheet.Cells["E7"].Value = "Specialist";
                worksheet.Cells["F7"].Value = "SI No.";
                worksheet.Cells["G7"].Value = "COS #";
                worksheet.Cells["H7"].Value = "OTC COS #";
                worksheet.Cells["I7"].Value = "DR #";
                worksheet.Cells["J7"].Value = "OTC DR #";
                worksheet.Cells["K7"].Value = "PO #";
                worksheet.Cells["L7"].Value = "IS PO #";
                worksheet.Cells["M7"].Value = "Delivery Option";
                worksheet.Cells["N7"].Value = "Items";
                worksheet.Cells["O7"].Value = "Quantity";
                worksheet.Cells["P7"].Value = "Freight";
                worksheet.Cells["Q7"].Value = "Sales G. VAT";
                worksheet.Cells["R7"].Value = "VAT";
                worksheet.Cells["S7"].Value = "Sales N. VAT";
                worksheet.Cells["T7"].Value = "Freight N. VAT";
                worksheet.Cells["U7"].Value = "Commission";
                worksheet.Cells["V7"].Value = "Commissionee";
                worksheet.Cells["W7"].Value = "Remarks";

                // Add void/cancel columns — only for All or InvalidOnly
                bool showVoidCancelColumns = statusFilter != "ValidOnly";

                if (showVoidCancelColumns)
                {
                    worksheet.Cells["X7"].Value = "Voided By";
                    worksheet.Cells["Y7"].Value = "Voided Date";
                }

                // Apply styling to the header row
                string headerEndColumn = showVoidCancelColumns ? "Y7" : "W7";
                using (var range = worksheet.Cells[$"A7:{headerEndColumn}"])
                {
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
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
                string currencyFormat = "#,##0.0000";
                string currencyFormatTwoDecimal = "#,##0.00";

                var totalFreightAmount = 0m;
                var totalSalesNetOfVat = 0m;
                var totalFreightNetOfVat = 0m;
                var totalCommissionRate = 0m;
                var totalVat = 0m;
                var repoCalculator = _unitOfWork.FilprideDeliveryReceipt;
                var productList = GetOrderedProductNames(
                    salesReport,
                    sr => sr.DeliveryReceipt.CustomerOrderSlip!.ProductName);
                var customerTypeNames = Enum.GetValues<CustomerType>()
                    .Select(customerType => customerType.ToString())
                    .ToList();

                #region -- Initialize "Summary" variables

                    #region -- Overall

                        var retailOverallQuantitySum = 0m;
                        var retailOverallNetOfSalesSum = 0m;

                        var industrialOverallQuantitySum = 0m;
                        var industrialOverallNetOfSalesSum = 0m;

                        var governmentOverallQuantitySum = 0m;
                        var governmentOverallNetOfSalesSum = 0m;

                        var resellerOverallQuantitySum = 0m;
                        var resellerOverallNetOfSalesSum = 0m;

                    #endregion

                    #region -- totals of summary

                        var totalOverallQuantity = 0m;
                        var totalOverallNetOfSales = 0m;
                        var totalOverallAverageSellingPrice = 0m;

                    #endregion

                    var productMetricsByCustomerType = customerTypeNames.ToDictionary(
                        customerType => customerType,
                        _ => CreateSummaryMetricMap(productList),
                        StringComparer.OrdinalIgnoreCase);

                    var totalProductMetrics = CreateSummaryMetricMap(productList);

                #endregion

                foreach (var dr in salesReport)
                {
                    var isCustomerVatable = dr.DeliveryReceipt.CustomerOrderSlip?.VatType == SD.VatType_Vatable;
                    var isHaulerVatable = dr.DeliveryReceipt.HaulerVatType == SD.VatType_Vatable;
                    var freightAmount = dr.DeliveryReceipt.FreightAmount;
                    var segment = dr.DeliveryReceipt.TotalAmount;
                    var salesNetOfVat = isCustomerVatable ? NetOfVatOrZero(segment) : segment;
                    var vat = isCustomerVatable ? VatAmountOrZero(salesNetOfVat) : 0m;
                    var freightNetOfVat = isHaulerVatable ? NetOfVatOrZero(freightAmount) : freightAmount;
                    var quantity = dr.DeliveryReceipt.Quantity;

                    var customerType = dr.DeliveryReceipt.CustomerOrderSlip!.CustomerType;
                    var productName = dr.DeliveryReceipt.CustomerOrderSlip!.ProductName;

                    switch (customerType)
                    {
                        case nameof(CustomerType.Retail):
                            retailOverallQuantitySum += quantity;
                            retailOverallNetOfSalesSum += salesNetOfVat;
                            break;

                        case nameof(CustomerType.Industrial):
                            industrialOverallQuantitySum += quantity;
                            industrialOverallNetOfSalesSum += salesNetOfVat;
                            break;

                        case nameof(CustomerType.Government):
                            governmentOverallQuantitySum += quantity;
                            governmentOverallNetOfSalesSum += salesNetOfVat;
                            break;

                        case nameof(CustomerType.Reseller):
                            resellerOverallQuantitySum += quantity;
                            resellerOverallNetOfSalesSum += salesNetOfVat;
                            break;

                        default:
                            throw new ArgumentException("No customer type");
                    }

                    if (productMetricsByCustomerType.TryGetValue(customerType, out var productMetrics)
                        && productMetrics.TryGetValue(productName, out var productMetric))
                    {
                        productMetric.Quantity += quantity;
                        productMetric.NetOfSales += salesNetOfVat;
                    }

                    var poNumbers = string.Join(", ", dr.DeliveryReceipt.Details
                        .Where(detail => detail.PurchaseOrder != null)
                        .Select(detail => detail.PurchaseOrder!.PurchaseOrderNo)
                        .Where(value => !string.IsNullOrWhiteSpace(value))
                        .Distinct(StringComparer.OrdinalIgnoreCase));
                    var oldPoNumbers = string.Join(", ", dr.DeliveryReceipt.Details
                        .Where(detail => detail.PurchaseOrder != null)
                        .Select(detail => detail.PurchaseOrder!.OldPoNo)
                        .Where(value => !string.IsNullOrWhiteSpace(value))
                        .Distinct(StringComparer.OrdinalIgnoreCase));

                    worksheet.Cells[row, 1].Value = dr.DeliveryReceipt.DeliveredDate;
                    worksheet.Cells[row, 2].Value = dr.DeliveryReceipt.CustomerOrderSlip?.CustomerName;
                    worksheet.Cells[row, 3].Value = dr.DeliveryReceipt.CustomerOrderSlip?.Branch;
                    worksheet.Cells[row, 4].Value = dr.DeliveryReceipt.CustomerOrderSlip?.CustomerType;
                    worksheet.Cells[row, 5].Value = dr.DeliveryReceipt.CustomerOrderSlip?.AccountSpecialist;
                    worksheet.Cells[row, 6].Value = dr.SalesInvoiceNo;
                    worksheet.Cells[row, 7].Value = dr.DeliveryReceipt.CustomerOrderSlip?.CustomerOrderSlipNo;
                    worksheet.Cells[row, 8].Value = dr.DeliveryReceipt.CustomerOrderSlip?.OldCosNo;
                    worksheet.Cells[row, 9].Value = dr.DeliveryReceipt.DeliveryReceiptNo;
                    worksheet.Cells[row, 10].Value = dr.DeliveryReceipt.ManualDrNo;
                    worksheet.Cells[row, 11].Value = !string.IsNullOrWhiteSpace(poNumbers) ? poNumbers : dr.DeliveryReceipt.PurchaseOrder?.PurchaseOrderNo;
                    worksheet.Cells[row, 12].Value = !string.IsNullOrWhiteSpace(oldPoNumbers) ? oldPoNumbers : dr.DeliveryReceipt.PurchaseOrder?.OldPoNo;
                    worksheet.Cells[row, 13].Value = dr.DeliveryReceipt.CustomerOrderSlip?.DeliveryOption;
                    worksheet.Cells[row, 14].Value = dr.DeliveryReceipt.CustomerOrderSlip!.ProductName;
                    worksheet.Cells[row, 15].Value = dr.DeliveryReceipt.Quantity;
                    worksheet.Cells[row, 16].Value = freightAmount;
                    worksheet.Cells[row, 17].Value = segment;
                    worksheet.Cells[row, 18].Value = vat;
                    worksheet.Cells[row, 19].Value = salesNetOfVat;
                    worksheet.Cells[row, 20].Value = freightNetOfVat;
                    worksheet.Cells[row, 21].Value = dr.DeliveryReceipt.CustomerOrderSlip?.CommissionRate;
                    worksheet.Cells[row, 22].Value = dr.DeliveryReceipt.CustomerOrderSlip?.CommissioneeName;
                    worksheet.Cells[row, 23].Value = dr.DeliveryReceipt.Remarks;

                    // Add void/cancel data — only for All or InvalidOnly
                    if (showVoidCancelColumns)
                    {
                        worksheet.Cells[row, 24].Value = dr.DeliveryReceipt.VoidedBy;
                        worksheet.Cells[row, 25].Value = dr.DeliveryReceipt.VoidedDate;
                        if (dr.DeliveryReceipt.VoidedDate.HasValue)
                        {
                            worksheet.Cells[row, 25].Style.Numberformat.Format = "MMM/dd/yyyy";
                        }
                    }

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 21].Style.Numberformat.Format = currencyFormat;

                    row++;

                    totalFreightAmount += freightAmount;
                    totalVat += vat;
                    totalSalesNetOfVat += salesNetOfVat;
                    totalFreightNetOfVat += freightNetOfVat;
                    totalCommissionRate += dr.DeliveryReceipt.CustomerOrderSlip?.CommissionRate ?? 0m;
                }

                #region -- Computation of totals for summary --

                // Computation of total for Overall
                totalOverallQuantity = retailOverallQuantitySum + industrialOverallQuantitySum + governmentOverallQuantitySum + resellerOverallQuantitySum;
                totalOverallNetOfSales = retailOverallNetOfSalesSum + industrialOverallNetOfSalesSum + governmentOverallNetOfSalesSum + resellerOverallNetOfSalesSum;
                totalOverallAverageSellingPrice = ComputeAverageSellingPrice(totalOverallNetOfSales, totalOverallQuantity);

                foreach (var productName in productList)
                {
                    var totalMetric = totalProductMetrics[productName];

                    foreach (var customerTypeName in customerTypeNames)
                    {
                        var customerMetric = productMetricsByCustomerType[customerTypeName][productName];
                        totalMetric.Quantity += customerMetric.Quantity;
                        totalMetric.NetOfSales += customerMetric.NetOfSales;
                    }
                }

                #endregion

                worksheet.Cells[row, 14].Value = "Total ";
                worksheet.Cells[row, 15].Value = totalQuantity;
                worksheet.Cells[row, 16].Value = totalFreightAmount;
                worksheet.Cells[row, 17].Value = totalAmount;
                worksheet.Cells[row, 18].Value = totalVat;
                worksheet.Cells[row, 19].Value = totalSalesNetOfVat;
                worksheet.Cells[row, 20].Value = totalFreightNetOfVat;
                worksheet.Cells[row, 21].Value = salesReport.Count > 0 ? DivideOrZero(totalCommissionRate, salesReport.Count) : 0m;

                worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 21].Style.Numberformat.Format = currencyFormat;

                // Apply style to subtotal row
                int lastColumn = showVoidCancelColumns ? 25 : 23;
                using (var range = worksheet.Cells[row, 1, row, lastColumn])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 13, row, lastColumn])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                var rowForSummary = row + 8;
                var summaryProductSectionStartColumn = 7;
                var summaryProductSectionWidth = 3;
                var summaryProductSectionGap = 1;

                // Set the column headers
                var mergedCellForOverall = worksheet.Cells[rowForSummary - 2, 3, rowForSummary - 2, 5];
                mergedCellForOverall.Merge = true;
                mergedCellForOverall.Value = "Overall";
                mergedCellForOverall.Style.Font.Size = 13;
                mergedCellForOverall.Style.Font.Bold = true;
                worksheet.Cells[rowForSummary - 2, 3, rowForSummary - 2, 5].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                var textStyleForSummary = worksheet.Cells[rowForSummary - 3, 2];
                textStyleForSummary.Style.Font.Size = 16;
                textStyleForSummary.Style.Font.Bold = true;

                worksheet.Cells[rowForSummary - 3, 2].Value = "Summary";
                worksheet.Cells[rowForSummary - 1, 2].Value = "Segment";
                worksheet.Cells[rowForSummary - 1, 3].Value = "Volume";
                worksheet.Cells[rowForSummary - 1, 4].Value = "Sales N. VAT";
                worksheet.Cells[rowForSummary - 1, 5].Value = "Ave. SP";

                worksheet.Cells[rowForSummary - 1, 2, rowForSummary - 1, 5].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                // Apply styling to the header row for Overall
                using (var range = worksheet.Cells[rowForSummary - 1, 2, rowForSummary - 1, 5])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                // Apply style to subtotal row for Overall
                using (var range = worksheet.Cells[rowForSummary + 4, 2, rowForSummary + 4, 5])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.Yellow);
                }

                using (var range = worksheet.Cells[rowForSummary + 4, 2, rowForSummary + 4, 5])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin; // Single top border
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double; // Double bottom border
                }

                foreach (var (productName, index) in productList.Select((productName, index) => (productName, index)))
                {
                    var productSectionStartColumn = summaryProductSectionStartColumn + (index * (summaryProductSectionWidth + summaryProductSectionGap));
                    var productSectionEndColumn = productSectionStartColumn + summaryProductSectionWidth - 1;

                    var mergedProductHeader = worksheet.Cells[rowForSummary - 2, productSectionStartColumn, rowForSummary - 2, productSectionEndColumn];
                    mergedProductHeader.Merge = true;
                    mergedProductHeader.Value = productName;
                    mergedProductHeader.Style.Font.Size = 13;
                    mergedProductHeader.Style.Font.Bold = true;
                    worksheet.Cells[rowForSummary - 2, productSectionStartColumn, rowForSummary - 2, productSectionEndColumn].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                    worksheet.Cells[rowForSummary - 1, productSectionStartColumn].Value = "Volume";
                    worksheet.Cells[rowForSummary - 1, productSectionStartColumn + 1].Value = "Sales N. VAT";
                    worksheet.Cells[rowForSummary - 1, productSectionStartColumn + 2].Value = "Ave. SP";
                    worksheet.Cells[rowForSummary - 1, productSectionStartColumn, rowForSummary - 1, productSectionEndColumn].Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

                    using (var range = worksheet.Cells[rowForSummary - 1, productSectionStartColumn, rowForSummary - 1, productSectionEndColumn])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                        range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                    }

                    using (var range = worksheet.Cells[rowForSummary + customerTypeNames.Count, productSectionStartColumn, rowForSummary + customerTypeNames.Count, productSectionEndColumn])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.Yellow);
                        range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                    }
                }

                foreach (var customerType in customerTypeNames)
                {
                    SummaryMetric overallMetric;

                    // Assign Values to Cells
                    switch (customerType)
                    {
                        case nameof(CustomerType.Retail):
                            worksheet.Cells[rowForSummary, 2].Value = nameof(CustomerType.Retail);
                            overallMetric = new SummaryMetric
                            {
                                Quantity = retailOverallQuantitySum,
                                NetOfSales = retailOverallNetOfSalesSum
                            };
                            break;

                        case nameof(CustomerType.Industrial):
                            worksheet.Cells[rowForSummary, 2].Value = nameof(CustomerType.Industrial);
                            overallMetric = new SummaryMetric
                            {
                                Quantity = industrialOverallQuantitySum,
                                NetOfSales = industrialOverallNetOfSalesSum
                            };
                            break;

                        case nameof(CustomerType.Government):
                            worksheet.Cells[rowForSummary, 2].Value = nameof(CustomerType.Government);
                            overallMetric = new SummaryMetric
                            {
                                Quantity = governmentOverallQuantitySum,
                                NetOfSales = governmentOverallNetOfSalesSum
                            };
                            break;

                        case nameof(CustomerType.Reseller):
                            worksheet.Cells[rowForSummary, 2].Value = nameof(CustomerType.Reseller);
                            overallMetric = new SummaryMetric
                            {
                                Quantity = resellerOverallQuantitySum,
                                NetOfSales = resellerOverallNetOfSalesSum
                            };
                            break;

                        default:
                            throw new ArgumentException("No customer type");
                    }

                    worksheet.Cells[rowForSummary, 3].Value = overallMetric.Quantity;
                    worksheet.Cells[rowForSummary, 4].Value = overallMetric.NetOfSales;
                    worksheet.Cells[rowForSummary, 5].Value = ComputeAverageSellingPrice(overallMetric.NetOfSales, overallMetric.Quantity);

                    foreach (var (productName, index) in productList.Select((productName, index) => (productName, index)))
                    {
                        var productSectionStartColumn = summaryProductSectionStartColumn + (index * (summaryProductSectionWidth + summaryProductSectionGap));
                        var productMetric = productMetricsByCustomerType[customerType][productName];

                        worksheet.Cells[rowForSummary, productSectionStartColumn].Value = productMetric.Quantity;
                        worksheet.Cells[rowForSummary, productSectionStartColumn + 1].Value = productMetric.NetOfSales;
                        worksheet.Cells[rowForSummary, productSectionStartColumn + 2].Value = ComputeAverageSellingPrice(productMetric.NetOfSales, productMetric.Quantity);
                    }

                    //Column style for Overall summary
                    worksheet.Cells[rowForSummary, 3].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[rowForSummary, 4].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[rowForSummary, 5].Style.Numberformat.Format = currencyFormat;

                    foreach (var (_, index) in productList.Select((productName, index) => (productName, index)))
                    {
                        var productSectionStartColumn = summaryProductSectionStartColumn + (index * (summaryProductSectionWidth + summaryProductSectionGap));
                        worksheet.Cells[rowForSummary, productSectionStartColumn].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[rowForSummary, productSectionStartColumn + 1].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[rowForSummary, productSectionStartColumn + 2].Style.Numberformat.Format = currencyFormat;
                    }

                    rowForSummary++;
                }

                var styleOfTotal = worksheet.Cells[rowForSummary, 2];
                styleOfTotal.Value = "Total";
                styleOfTotal.Style.Font.Size = 13;
                styleOfTotal.Style.Font.Bold = true;

                worksheet.Cells[rowForSummary, 3].Value = totalOverallQuantity;
                worksheet.Cells[rowForSummary, 4].Value = totalOverallNetOfSales;
                worksheet.Cells[rowForSummary, 5].Value = totalOverallAverageSellingPrice;

                worksheet.Cells[rowForSummary, 3].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[rowForSummary, 4].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[rowForSummary, 5].Style.Numberformat.Format = currencyFormat;

                foreach (var (productName, index) in productList.Select((productName, index) => (productName, index)))
                {
                    var productSectionStartColumn = summaryProductSectionStartColumn + (index * (summaryProductSectionWidth + summaryProductSectionGap));
                    var totalMetric = totalProductMetrics[productName];

                    worksheet.Cells[rowForSummary, productSectionStartColumn].Value = totalMetric.Quantity;
                    worksheet.Cells[rowForSummary, productSectionStartColumn + 1].Value = totalMetric.NetOfSales;
                    worksheet.Cells[rowForSummary, productSectionStartColumn + 2].Value = ComputeAverageSellingPrice(totalMetric.NetOfSales, totalMetric.Quantity);

                    worksheet.Cells[rowForSummary, productSectionStartColumn].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[rowForSummary, productSectionStartColumn + 1].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[rowForSummary, productSectionStartColumn + 2].Style.Numberformat.Format = currencyFormat;
                }

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 3);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate sales report excel file", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var fileName = $"Sales_Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx";
                var stream = new MemoryStream();
                await package.SaveAsAsync(stream, cancellationToken);
                stream.Position = 0;
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate sales report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(SalesReport));
            }
        }

        #endregion

        [HttpGet]
        public IActionResult PostedCollection()
        {
            return View();
        }

        #region -- Generate Collection Excel File --

            public async Task<IActionResult> GeneratePostedCollectionExcelFile(ViewModelBook model, CancellationToken cancellationToken)
            {
                if (!ModelState.IsValid)
                {
                    TempData["warning"] = "Please input date range";
                    return RedirectToAction(nameof(PostedCollection));
                }

                try
                {
                    var dateFrom = model.DateFrom;
                    var dateTo = model.DateTo;
                    var extractedBy = GetUserFullName();

                    var statusFilter = NormalizeStatusFilter(model.StatusFilter);

                    var collectionReceiptReport = await _unitOfWork.FilprideReport
                        .GetCollectionReceiptReport(model.DateFrom, model.DateTo, model.CollectionDateSelectionType, statusFilter, cancellationToken);

                    var multipleSalesInvoiceIds = collectionReceiptReport
                        .Where(cr => cr.MultipleSIId is { Length: > 0 })
                        .SelectMany(cr => cr.MultipleSIId!)
                        .Distinct()
                        .ToList();

                    var salesInvoicesById = multipleSalesInvoiceIds.Count == 0
                        ? new Dictionary<int, FilprideSalesInvoice>()
                        : await _dbContext.FilprideSalesInvoices
                            .AsNoTracking()
                            .Include(si => si.CustomerOrderSlip)
                            .Where(si => multipleSalesInvoiceIds.Contains(si.SalesInvoiceId))
                            .ToDictionaryAsync(si => si.SalesInvoiceId, cancellationToken);

                    var multipleServiceInvoiceIds = collectionReceiptReport
                        .Where(cr => cr.MultipleSVId is { Length: > 0 })
                        .SelectMany(cr => cr.MultipleSVId!)
                        .Distinct()
                        .ToList();
                    var serviceInvoicesById = multipleServiceInvoiceIds.Count == 0
                        ? new Dictionary<int, FilprideServiceInvoice>()
                        : await _dbContext.FilprideServiceInvoices
                            .AsNoTracking()
                            .Where(sv => multipleServiceInvoiceIds.Contains(sv.ServiceInvoiceId))
                            .ToDictionaryAsync(sv => sv.ServiceInvoiceId, cancellationToken);

                    using var package = new ExcelPackage();
                    var worksheet = package.Workbook.Worksheets.Add("COLLECTION");

                    var mergedCells = worksheet.Cells["A1:C1"];
                    mergedCells.Merge = true;
                    mergedCells.Value = "COLLECTION";
                    mergedCells.Style.Font.Size = 16;

                    worksheet.Cells["A2"].Value = "Date Range:";
                    worksheet.Cells["A3"].Value = "Generated By:";
                    worksheet.Cells["A4"].Value = "Company:";
                    worksheet.Cells["A5"].Value = "Status Filter:";
                    worksheet.Cells["A6"].Value = "Date and Time Generated:";

                    worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                    worksheet.Cells["B3"].Value = $"{extractedBy}";
                    worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                    worksheet.Cells["B5"].Value = GetStatusFilterLabel(statusFilter);
                    worksheet.Cells["B6"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                    bool showVoidCancelColumns = statusFilter != "ValidOnly";

                    worksheet.Cells["A7"].Value = "CUSTOMER No.";
                    worksheet.Cells["B7"].Value = "CUSTOMER NAME";
                    worksheet.Cells["C7"].Value = "ACCT. TYPE";
                    worksheet.Cells["D7"].Value = "COLLECTION DATE";
                    worksheet.Cells["E7"].Value = "INVOICE DATE";
                    worksheet.Cells["F7"].Value = "CR No.";
                    worksheet.Cells["G7"].Value = "INVOICE No.";
                    worksheet.Cells["H7"].Value = "REFERENCE No.";
                    worksheet.Cells["I7"].Value = "TERMS";
                    worksheet.Cells["J7"].Value = "DUE DATE";
                    worksheet.Cells["K7"].Value = "CHECK DATE";
                    worksheet.Cells["L7"].Value = "DEPOSITED DATE";
                    worksheet.Cells["M7"].Value = "BANK";
                    worksheet.Cells["N7"].Value = "CHECK No.";
                    worksheet.Cells["O7"].Value = "CHECK AMOUNT.";
                    worksheet.Cells["P7"].Value = "EWT";
                    worksheet.Cells["Q7"].Value = "WVAT";
                    worksheet.Cells["R7"].Value = "PREVIOUS";
                    worksheet.Cells["S7"].Value = "CURRENT";
                    worksheet.Cells["T7"].Value = "ADVANCE";
                    worksheet.Cells["U7"].Value = "TOTAL";

                    if (showVoidCancelColumns)
                    {
                        worksheet.Cells["V7"].Value = "VOIDED BY";
                        worksheet.Cells["W7"].Value = "VOIDED DATE";
                    }

                    worksheet.Cells[showVoidCancelColumns ? "X7" : "V7"].Value = "STATUS";

                    string headerEndColumn = showVoidCancelColumns ? "X7" : "V7";
                    var headerCells = worksheet.Cells[$"A7:{headerEndColumn}"];
                    headerCells.Style.Font.Size = 11;
                    headerCells.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    headerCells.Style.Fill.BackgroundColor.SetColor(Color.DarkGray);
                    headerCells.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    headerCells.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                    headerCells.Style.WrapText = false;
                    headerCells.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                    headerCells.Style.Font.Bold = true;

                    var row = 8;
                    var startingRow = row - 1;
                    var currencyFormat = "#,##0.00";
                    var dateTextFormat = "MMM/dd/yyyy";
                    decimal totalCheckAmount = 0;
                    decimal totalEwtAmount = 0;
                    decimal totalWvatAmount = 0;
                    decimal totalAmount = 0;
                    decimal totalPreviousAmount = 0;
                    decimal totalCurrentAmount = 0;
                    decimal totalAdvanceAmount = 0;

                    void WriteVoidColumns(int targetRow, FilprideCollectionReceipt collectionReceipt)
                    {
                        if (!showVoidCancelColumns)
                        {
                            return;
                        }

                        worksheet.Cells[targetRow, 22].Value = collectionReceipt.VoidedBy;
                        worksheet.Cells[targetRow, 23].Value = collectionReceipt.VoidedDate;
                        if (collectionReceipt.VoidedDate.HasValue)
                        {
                            worksheet.Cells[targetRow, 23].Style.Numberformat.Format = dateTextFormat;
                        }
                    }

                    static void AllocateAmountByInvoiceMonth(
                        DateOnly collectionDate,
                        DateOnly invoiceDate,
                        decimal amount,
                        ref decimal previousAmount,
                        ref decimal currentAmount,
                        ref decimal advanceAmount)
                    {
                        var collectionMonth = (collectionDate.Year * 12) + collectionDate.Month;
                        var invoiceMonth = (invoiceDate.Year * 12) + invoiceDate.Month;

                        if (invoiceMonth < collectionMonth)
                        {
                            previousAmount += amount;
                        }
                        else if (invoiceMonth > collectionMonth)
                        {
                            advanceAmount += amount;
                        }
                        else
                        {
                            currentAmount += amount;
                        }
                    }

                    void WriteCollectionRow(
                        FilprideCollectionReceipt collectionReceipt,
                        string? customerName,
                        string? customerType,
                        IEnumerable<(DateOnly InvoiceDate, decimal Amount)> invoiceAllocations,
                        object? invoiceDate,
                        string? invoiceNo,
                        string? terms,
                        object? dueDate,
                        bool formatInvoiceDate,
                        bool formatDueDate)
                    {
                        decimal previousAmount = 0m;
                        decimal currentAmount = 0m;
                        decimal advanceAmount = 0m;

                        foreach (var allocation in invoiceAllocations)
                        {
                            AllocateAmountByInvoiceMonth(
                                collectionReceipt.TransactionDate,
                                allocation.InvoiceDate,
                                allocation.Amount,
                                ref previousAmount,
                                ref currentAmount,
                                ref advanceAmount);
                        }

                        var totalCollectionAmount = collectionReceipt.Total;

                        worksheet.Cells[row, 1].Value = collectionReceipt.Customer?.CustomerCode;
                        worksheet.Cells[row, 2].Value = customerName;
                        worksheet.Cells[row, 3].Value = customerType;
                        worksheet.Cells[row, 4].Value = collectionReceipt.TransactionDate;
                        worksheet.Cells[row, 5].Value = invoiceDate;
                        worksheet.Cells[row, 6].Value = collectionReceipt.CollectionReceiptNo;
                        worksheet.Cells[row, 7].Value = invoiceNo;
                        worksheet.Cells[row, 8].Value = collectionReceipt.ReferenceNo;
                        worksheet.Cells[row, 9].Value = terms;
                        worksheet.Cells[row, 10].Value = dueDate;
                        worksheet.Cells[row, 11].Value = collectionReceipt.CheckDate;
                        worksheet.Cells[row, 12].Value = collectionReceipt.DepositedDate;
                        worksheet.Cells[row, 13].Value = $"{collectionReceipt.BankAccount?.Bank} {collectionReceipt.BankAccountNumber}";
                        worksheet.Cells[row, 14].Value = collectionReceipt.CheckNo;
                        worksheet.Cells[row, 15].Value = collectionReceipt.CheckAmount != 0 ? collectionReceipt.CheckAmount : null;
                        worksheet.Cells[row, 16].Value = collectionReceipt.EWT != 0 ? collectionReceipt.EWT : null;
                        worksheet.Cells[row, 17].Value = collectionReceipt.WVAT != 0 ? collectionReceipt.WVAT : null;
                        worksheet.Cells[row, 18].Value = previousAmount != 0 ? previousAmount : null;
                        worksheet.Cells[row, 19].Value = currentAmount != 0 ? currentAmount : null;
                        worksheet.Cells[row, 20].Value = advanceAmount != 0 ? advanceAmount : null;
                        worksheet.Cells[row, 21].Value = totalCollectionAmount != 0 ? totalCollectionAmount : null;
                        worksheet.Cells[row, showVoidCancelColumns ? 24 : 22].Value = collectionReceipt.Status;

                        worksheet.Cells[row, 4].Style.Numberformat.Format = dateTextFormat;

                        if (formatInvoiceDate)
                        {
                            worksheet.Cells[row, 5].Style.Numberformat.Format = dateTextFormat;
                        }

                        if (formatDueDate)
                        {
                            worksheet.Cells[row, 10].Style.Numberformat.Format = dateTextFormat;
                        }

                        if (collectionReceipt.CheckDate.HasValue)
                        {
                            worksheet.Cells[row, 11].Style.Numberformat.Format = dateTextFormat;
                        }

                        if (collectionReceipt.DepositedDate.HasValue)
                        {
                            worksheet.Cells[row, 12].Style.Numberformat.Format = dateTextFormat;
                        }

                        worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 21].Style.Numberformat.Format = currencyFormat;

                        WriteVoidColumns(row, collectionReceipt);

                        totalCheckAmount += collectionReceipt.CheckAmount;
                        totalEwtAmount += collectionReceipt.EWT;
                        totalWvatAmount += collectionReceipt.WVAT;
                        totalPreviousAmount += previousAmount;
                        totalCurrentAmount += currentAmount;
                        totalAdvanceAmount += advanceAmount;
                        totalAmount += totalCollectionAmount;
                        row++;
                    }

                    foreach (var cr in collectionReceiptReport)
                    {
                        if (cr.SalesInvoiceId != null)
                        {
                            WriteCollectionRow(
                                cr,
                                cr.SalesInvoice?.CustomerOrderSlip?.CustomerName ?? cr.Customer?.CustomerName,
                                cr.SalesInvoice?.CustomerOrderSlip?.CustomerType ?? cr.Customer?.CustomerType,
                                cr.SalesInvoice is null
                                    ? Enumerable.Empty<(DateOnly InvoiceDate, decimal Amount)>()
                                    : new List<(DateOnly InvoiceDate, decimal Amount)>
                                    {
                                        (
                                            cr.SalesInvoice.TransactionDate,
                                            cr.Total
                                        )
                                    },
                                cr.SalesInvoice?.TransactionDate,
                                cr.SalesInvoice?.SalesInvoiceNo,
                                cr.SalesInvoice?.Terms,
                                cr.SalesInvoice?.DueDate,
                                formatInvoiceDate: true,
                                formatDueDate: true);
                            continue;
                        }

                        if (cr.ServiceInvoiceId != null)
                        {
                            WriteCollectionRow(
                                cr,
                                cr.ServiceInvoice?.CustomerName,
                                cr.Customer?.CustomerType,
                                cr.ServiceInvoice is null
                                    ? Enumerable.Empty<(DateOnly InvoiceDate, decimal Amount)>()
                                    : new List<(DateOnly InvoiceDate, decimal Amount)>
                                    {
                                        (
                                            DateOnly.FromDateTime(cr.ServiceInvoice.CreatedDate),
                                            cr.Total
                                        )
                                    },
                                cr.ServiceInvoice?.CreatedDate,
                                cr.ServiceInvoice?.ServiceInvoiceNo,
                                null,
                                cr.ServiceInvoice?.DueDate,
                                formatInvoiceDate: true,
                                formatDueDate: true);
                            continue;
                        }

                        if (cr.MultipleSIId != null)
                        {
                            var salesInvoices = new List<FilprideSalesInvoice>();
                            foreach (var salesInvoiceId in cr.MultipleSIId)
                            {
                                if (salesInvoicesById.TryGetValue(salesInvoiceId, out var salesInvoice))
                                {
                                    salesInvoices.Add(salesInvoice);
                                }
                            }

                            var firstSalesInvoice = salesInvoices.FirstOrDefault();
                            var invoiceDates = string.Join(Environment.NewLine, salesInvoices.Select(sales => sales.TransactionDate.ToString(dateTextFormat)));
                            var invoiceNumbers = string.Join(Environment.NewLine, salesInvoices.Select(sales => sales.SalesInvoiceNo));
                            var terms = string.Join(Environment.NewLine, salesInvoices.Select(sales => sales.Terms));
                            var dueDates = string.Join(Environment.NewLine, salesInvoices.Select(sales => sales.DueDate.ToString(dateTextFormat)));
                            var invoiceAllocations = salesInvoices
                                .Select((salesInvoice, index) => (
                                    salesInvoice.TransactionDate,
                                    cr.SIMultipleAmount != null && index < cr.SIMultipleAmount.Length
                                        ? cr.SIMultipleAmount[index]
                                        : 0m))
                                .ToArray();

                            WriteCollectionRow(
                                cr,
                                firstSalesInvoice?.CustomerOrderSlip?.CustomerName ?? cr.Customer?.CustomerName,
                                firstSalesInvoice?.CustomerOrderSlip?.CustomerType ?? cr.Customer?.CustomerType,
                                invoiceAllocations,
                                invoiceDates,
                                invoiceNumbers,
                                terms,
                                dueDates,
                                formatInvoiceDate: false,
                                formatDueDate: false);
                        }
                        else if (cr.MultipleSVId != null)
                        {
                            var serviceInvoices = cr.MultipleSVId
                                .Where(serviceInvoicesById.ContainsKey)
                                .Select(id => serviceInvoicesById[id])
                                .ToList();
                            WriteCollectionRow(
                                cr,
                                cr.Customer?.CustomerName,
                                cr.Customer?.CustomerType,
                                serviceInvoices.Select((invoice, index) => (
                                    DateOnly.FromDateTime(invoice.CreatedDate),
                                    cr.SVMultipleAmount != null && index < cr.SVMultipleAmount.Length
                                        ? cr.SVMultipleAmount[index]
                                        : 0m)),
                                string.Join(Environment.NewLine, serviceInvoices.Select(sv => sv.CreatedDate.ToString(dateTextFormat))),
                                string.Join(Environment.NewLine, serviceInvoices.Select(sv => sv.ServiceInvoiceNo)),
                                null,
                                string.Join(Environment.NewLine, serviceInvoices.Select(sv => sv.DueDate.ToString(dateTextFormat))),
                                formatInvoiceDate: false,
                                formatDueDate: false);
                        }
                    }

                    int lastColumn = showVoidCancelColumns ? 24 : 22;

                    if (row == 8)
                    {
                        TempData["info"] = "No records found!";
                        return RedirectToAction(nameof(PostedCollection));
                    }

                    worksheet.Cells[row, 14].Value = "Total:";
                    worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 15].Value = totalCheckAmount;
                    worksheet.Cells[row, 16].Value = totalEwtAmount;
                    worksheet.Cells[row, 17].Value = totalWvatAmount;
                    worksheet.Cells[row, 18].Value = totalPreviousAmount;
                    worksheet.Cells[row, 19].Value = totalCurrentAmount;
                    worksheet.Cells[row, 20].Value = totalAdvanceAmount;
                    worksheet.Cells[row, 21].Value = totalAmount;
                    worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 21].Style.Numberformat.Format = currencyFormat;

                    using (var range = worksheet.Cells[row, 1, row, lastColumn])
                    {
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.Yellow);
                        range.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                    }
                    using (var range = worksheet.Cells[row, 13, row, 21])
                    {
                        range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                        range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        range.Style.Font.Bold = true;
                    }

                    int lastRow = row - 1;
                    using (var range = worksheet.Cells[8, 1, lastRow, lastColumn])
                    {
                        range.Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                    }

                    using (var range = worksheet.Cells[8, 4, lastRow, 11])
                    {
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                    }

                    using (var range = worksheet.Cells[startingRow - 1, 14, lastRow, 21])
                    {
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    }

                    worksheet.Cells.AutoFitColumns();
                    worksheet.Row(7).Height = 22;
                    worksheet.Column(4).Width = 18;
                    worksheet.Column(5).Width = 22;
                    worksheet.Column(7).Width = 20;
                    worksheet.Column(9).Width = 14;
                    worksheet.Column(10).Width = 22;
                    worksheet.Column(12).Width = 18;
                    worksheet.Column(13).Width = 24;
                    worksheet.Column(4).Style.WrapText = true;
                    worksheet.Column(5).Style.WrapText = true;
                    worksheet.Column(7).Style.WrapText = true;
                    worksheet.Column(9).Style.WrapText = true;
                    worksheet.Column(10).Style.WrapText = true;
                    worksheet.Column(12).Style.WrapText = true;
                    worksheet.Column(13).Style.WrapText = true;
                    worksheet.Column(4).Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                    worksheet.Column(5).Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                    worksheet.Column(7).Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                    worksheet.Column(9).Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                    worksheet.Column(10).Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                    worksheet.Column(12).Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                    worksheet.Column(13).Style.VerticalAlignment = ExcelVerticalAlignment.Top;
                    worksheet.Row(7).Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                    worksheet.Row(7).Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                    worksheet.Row(7).Style.WrapText = false;
                    worksheet.Cells[$"A7:{headerEndColumn}"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                    worksheet.Cells[$"A7:{headerEndColumn}"].Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                    worksheet.Cells[$"A7:{headerEndColumn}"].Style.WrapText = false;
                    worksheet.View.FreezePanes(8, 1);

                    #region -- Audit Trail --

                    FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate posted collection report excel file", "Accounts Receivable Report");
                    await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                    #endregion

                    var fileName = $"Collection_Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx";
                    var stream = new MemoryStream();
                    await package.SaveAsAsync(stream, cancellationToken);
                    stream.Position = 0;
                    return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
                }
                catch (Exception ex)
                {
                    ViewData["error"] = ex.Message;
                    _logger.LogError(ex, "Failed to generate posted collection report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                        ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                    return RedirectToAction(nameof(PostedCollection));
                }
            }

        #endregion -- Generate Posted Collection Excel File --

        [HttpGet]
        public async Task<IActionResult> AgingReport(CancellationToken cancellationToken)
        {
            ViewModelBook viewModel = new()
            {
                InvoicesFrom = await _unitOfWork.FilprideReport.GetBeginningReceivablesDateAsync(cancellationToken)
            };

            return View(viewModel);
        }

        #region -- Generate Aging Report Excel File --

        public async Task<IActionResult> GenerateAgingReportExcelFile(ViewModelBook model, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "Please input the as of date";
                return RedirectToAction(nameof(AgingReport));
            }

            try
            {
                var extractedBy = GetUserFullName();

                var invoices = await _unitOfWork.FilprideReport
                    .GetOpenReceivablesAsync(model.DateTo, model.InvoicesFrom, cancellationToken: cancellationToken);

                if (invoices.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(AgingReport));
                }
                // Create the Excel package
                using var package = new ExcelPackage();
                // Add a new worksheet to the Excel package
                var worksheet = package.Workbook.Worksheets.Add("AgingReport");

                // Set the column headers
                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "AGING REPORT";
                mergedCells.Style.Font.Size = 13;

                worksheet.Cells["A2"].Value = "As of:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = model.InvoicesFrom.HasValue
                    ? $"{model.DateTo.ToString(SD.Date_Format)} (invoices dated from {model.InvoicesFrom.Value.ToString(SD.Date_Format)})"
                    : model.DateTo.ToString(SD.Date_Format);
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "MONTH";
                worksheet.Cells["B7"].Value = "CUSTOMER NAME";
                worksheet.Cells["C7"].Value = "ACCT. TYPE";
                worksheet.Cells["D7"].Value = "TERMS";
                worksheet.Cells["E7"].Value = "EWT %";
                worksheet.Cells["F7"].Value = "SALES DATE";
                worksheet.Cells["G7"].Value = "DUE DATE";
                worksheet.Cells["H7"].Value = "INVOICE No.";
                worksheet.Cells["I7"].Value = "DR";
                worksheet.Cells["J7"].Value = "GROSS";
                worksheet.Cells["K7"].Value = "PARTIAL COLLECTIONS";
                worksheet.Cells["L7"].Value = "DM / CM / DISCOUNT";
                worksheet.Cells["M7"].Value = "ADJUSTED GROSS";
                worksheet.Cells["N7"].Value = "EWT";
                worksheet.Cells["O7"].Value = "NET OF VAT";
                worksheet.Cells["P7"].Value = "VCF";
                worksheet.Cells["Q7"].Value = "RETENTION AMOUNT";
                worksheet.Cells["R7"].Value = "ADJUSTED NET";
                worksheet.Cells["S7"].Value = "DAYS DUE";
                worksheet.Cells["T7"].Value = "CURRENT";
                worksheet.Cells["U7"].Value = "1-30 DAYS";
                worksheet.Cells["V7"].Value = "31-60 DAYS";
                worksheet.Cells["W7"].Value = "61-90 DAYS";
                worksheet.Cells["X7"].Value = "OVER 90 DAYS";

                // Apply styling to the header row
                using (var range = worksheet.Cells["A7:X7"])
                {
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                // Populate the data rows
                var row = 8;
                var currencyFormat = "#,##0.00";

                var totalWithHoldingTaxAmount = 0m;
                var totalNetOfVatAmount = 0m;
                var totalVcfAmount = 0m;
                var totalRetentionAmount = 0m;
                var totalAdjustedNet = 0m;

                foreach (var invoice in invoices)
                {
                    var netDiscount = invoice.Amount - invoice.Discount;
                    var netOfVatAmount = invoice.VatType == SD.VatType_Vatable
                        ? NetOfVatOrZero(netDiscount)
                        : netDiscount;
                    var withHoldingTaxAmount = EwtAmountOrZero(netOfVatAmount, invoice.EwtPercent);
                    var retentionAmount = invoice.RetentionRate * netOfVatAmount;
                    var vcfAmount = 0.0000m;
                    var adjustedGross = invoice.Balance - vcfAmount;
                    var adjustedNet = adjustedGross - retentionAmount;

                    worksheet.Cells[row, 1].Value = invoice.InvoiceDate.ToString("MMMM yyyy");
                    worksheet.Cells[row, 2].Value = invoice.CustomerName;
                    worksheet.Cells[row, 3].Value = invoice.CustomerType;
                    worksheet.Cells[row, 4].Value = invoice.Terms;
                    worksheet.Cells[row, 5].Value = invoice.IsWithholding ? "1" : "0";
                    worksheet.Cells[row, 6].Value = invoice.InvoiceDate;
                    worksheet.Cells[row, 7].Value = invoice.DueDate;
                    worksheet.Cells[row, 8].Value = invoice.InvoiceNo;
                    worksheet.Cells[row, 9].Value = invoice.DeliveryReceiptNo;
                    worksheet.Cells[row, 10].Value = invoice.Amount;
                    worksheet.Cells[row, 11].Value = invoice.AmountPaid;
                    worksheet.Cells[row, 12].Value = invoice.Adjustments;
                    worksheet.Cells[row, 13].Value = adjustedGross;
                    worksheet.Cells[row, 14].Value = withHoldingTaxAmount;
                    worksheet.Cells[row, 15].Value = netOfVatAmount;
                    worksheet.Cells[row, 16].Value = vcfAmount;
                    worksheet.Cells[row, 17].Value = retentionAmount;
                    worksheet.Cells[row, 18].Value = adjustedNet;
                    worksheet.Cells[row, 19].Value = invoice.DaysOverdue;
                    worksheet.Cells[row, 20].Value = invoice.Current;
                    worksheet.Cells[row, 21].Value = invoice.OneToThirtyDays;
                    worksheet.Cells[row, 22].Value = invoice.ThirtyOneToSixtyDays;
                    worksheet.Cells[row, 23].Value = invoice.SixtyOneToNinetyDays;
                    worksheet.Cells[row, 24].Value = invoice.OverNinetyDays;

                    worksheet.Cells[row, 6, row, 7].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 10, row, 18].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 20, row, 24].Style.Numberformat.Format = currencyFormat;

                    row++;

                    totalWithHoldingTaxAmount += withHoldingTaxAmount;
                    totalNetOfVatAmount += netOfVatAmount;
                    totalVcfAmount += vcfAmount;
                    totalRetentionAmount += retentionAmount;
                    totalAdjustedNet += adjustedNet;
                }

                worksheet.Cells[row, 9].Value = "Total ";
                worksheet.Cells[row, 10].Value = invoices.Sum(invoice => invoice.Amount);
                worksheet.Cells[row, 11].Value = invoices.Sum(invoice => invoice.AmountPaid);
                worksheet.Cells[row, 12].Value = invoices.Sum(invoice => invoice.Adjustments);
                worksheet.Cells[row, 13].Value = invoices.Sum(invoice => invoice.Balance) - totalVcfAmount;
                worksheet.Cells[row, 14].Value = totalWithHoldingTaxAmount;
                worksheet.Cells[row, 15].Value = totalNetOfVatAmount;
                worksheet.Cells[row, 16].Value = totalVcfAmount;
                worksheet.Cells[row, 17].Value = totalRetentionAmount;
                worksheet.Cells[row, 18].Value = totalAdjustedNet;
                worksheet.Cells[row, 20].Value = invoices.Sum(invoice => invoice.Current);
                worksheet.Cells[row, 21].Value = invoices.Sum(invoice => invoice.OneToThirtyDays);
                worksheet.Cells[row, 22].Value = invoices.Sum(invoice => invoice.ThirtyOneToSixtyDays);
                worksheet.Cells[row, 23].Value = invoices.Sum(invoice => invoice.SixtyOneToNinetyDays);
                worksheet.Cells[row, 24].Value = invoices.Sum(invoice => invoice.OverNinetyDays);

                worksheet.Cells[row, 10, row, 18].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 20, row, 24].Style.Numberformat.Format = currencyFormat;

                // Apply style to subtotal row
                using (var range = worksheet.Cells[row, 1, row, 24])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 9, row, 24])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin; // Single top border
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double; // Double bottom border
                }

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate aging report excel file", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var fileName = $"Aging_Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx";
                var stream = new MemoryStream();
                await package.SaveAsAsync(stream, cancellationToken);
                stream.Position = 0;
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate aging report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(AgingReport));
            }
        }

        #endregion

        #region -- Statement of Account --

        [HttpGet]
        public async Task<IActionResult> StatementOfAccount(CancellationToken cancellationToken)
        {
            ViewModelBook viewModel = new()
            {
                CustomerList = await _unitOfWork.GetFilprideCustomerListAsyncById(cancellationToken),
                InvoicesFrom = await _unitOfWork.FilprideReport.GetBeginningReceivablesDateAsync(cancellationToken)
            };

            return View(viewModel);
        }

        [HttpGet]
        public async Task<IActionResult> StatementOfAccountPreview(ViewModelBook model, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid || model.CustomerId == null)
            {
                TempData["warning"] = "Please select a customer and input the as of date";
                return RedirectToAction(nameof(StatementOfAccount));
            }

            try
            {
                var customer = await _unitOfWork.FilprideCustomer
                    .GetAsync(c => c.CustomerId == model.CustomerId, cancellationToken);

                if (customer == null)
                {
                    return NotFound();
                }

                var invoices = await _unitOfWork.FilprideReport
                    .GetOpenReceivablesAsync(model.DateTo, model.InvoicesFrom, customer.CustomerId, cancellationToken);

                if (invoices.Count == 0)
                {
                    TempData["info"] = $"{customer.CustomerName} has no unpaid invoices as of {model.DateTo.ToString(SD.Date_Format)}";
                    return RedirectToAction(nameof(StatementOfAccount));
                }

                var statement = new StatementOfAccountViewModel
                {
                    Customer = customer,
                    AsOf = model.DateTo,
                    InvoicesFrom = model.InvoicesFrom,
                    PreparedBy = GetUserFullName(),
                    Invoices = invoices
                };

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Preview statement of account of {customer.CustomerName} as of {model.DateTo.ToString(SD.Date_Format)}", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                return View(statement);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to preview statement of account. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(StatementOfAccount));
            }
        }

        #endregion

        [HttpGet]
        public async Task<IActionResult> ArPerCustomer()
        {

            ViewModelBook viewmodel = new()
            {
                CustomerList = await _unitOfWork.GetFilprideCustomerListAsyncById()
            };

            return View(viewmodel);
        }

        #region -- Generate AR Per Customer Excel File --

        public async Task<IActionResult> GenerateArPerCustomerExcelFile(ViewModelBook model, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid)
            {
                TempData["warning"] = "Please input date range";
                return RedirectToAction(nameof(ArPerCustomer));
            }

            try
            {
                var dateFrom = model.DateFrom;
                var dateTo = model.DateTo;
                var extractedBy = GetUserFullName();

                var statusFilter = NormalizeStatusFilter(model.StatusFilter);

                var salesInvoice = await _unitOfWork.FilprideReport
                    .GetARPerCustomerReport(model.DateFrom, model.DateTo, model.Customers, statusFilter, cancellationToken);

                if (!salesInvoice.Any())
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(ArPerCustomer));
                }

                // Create the Excel package
                using var package = new ExcelPackage();

                // Audit info columns — only for All or InvalidOnly
                bool showVoidCancelColumns = statusFilter != "ValidOnly";

                // Add a new worksheet to the Excel package
                var worksheet = package.Workbook.Worksheets.Add("ARPerCustomer");

                // Set the column headers
                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "AR PER CUSTOMER";
                mergedCells.Style.Font.Size = 13;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Status Filter:";
                worksheet.Cells["A6"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom.ToString(SD.Date_Format)} - {dateTo.ToString(SD.Date_Format)}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = GetStatusFilterLabel(statusFilter);
                worksheet.Cells["B6"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "CUSTOMER No.";
                worksheet.Cells["B7"].Value = "CUSTOMER NAME";
                worksheet.Cells["C7"].Value = "ACCT. TYPE";
                worksheet.Cells["D7"].Value = "TERMS";
                worksheet.Cells["E7"].Value = "TRAN. DATE";
                worksheet.Cells["F7"].Value = "DUE DATE";
                worksheet.Cells["G7"].Value = "INVOICE No.";
                worksheet.Cells["H7"].Value = "DR No.";
                worksheet.Cells["I7"].Value = "PO No.";
                worksheet.Cells["J7"].Value = "COS No.";
                worksheet.Cells["K7"].Value = "REMARKS";
                worksheet.Cells["L7"].Value = "PRODUCT";
                worksheet.Cells["M7"].Value = "QTY";
                worksheet.Cells["N7"].Value = "UNIT";
                worksheet.Cells["O7"].Value = "UNIT PRICE";
                worksheet.Cells["P7"].Value = "FREIGHT";
                worksheet.Cells["Q7"].Value = "FREIGHT/LTR";
                worksheet.Cells["R7"].Value = "VAT/LTR";
                worksheet.Cells["S7"].Value = "VAT AMT.";
                worksheet.Cells["T7"].Value = "TOTAL AMT. (G. VAT)";
                worksheet.Cells["U7"].Value = "DM";
                worksheet.Cells["V7"].Value = "CM";
                worksheet.Cells["W7"].Value = "AMT. PAID";
                worksheet.Cells["X7"].Value = "SI BALANCE";
                worksheet.Cells["Y7"].Value = "EWT AMT.";
                worksheet.Cells["Z7"].Value = "EWT PAID";
                worksheet.Cells["AA7"].Value = "CWT BALANCE";
                worksheet.Cells["AB7"].Value = "WVAT AMT.";
                worksheet.Cells["AC7"].Value = "WVAT PAID";
                worksheet.Cells["AD7"].Value = "CWVAT BALANCE";

                // Add void/cancel columns — only for All or InvalidOnly
                if (showVoidCancelColumns)
                {
                    worksheet.Cells["AE7"].Value = "VOIDED BY";
                    worksheet.Cells["AF7"].Value = "VOIDED DATE";
                }

                // Apply styling to the header row
                string headerEndColumn = showVoidCancelColumns ? "AF7" : "AD7";
                using (var range = worksheet.Cells[$"A7:{headerEndColumn}"])
                {
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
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
                string currencyFormat = "#,##0.0000";
                string currencyFormatTwoDecimal = "#,##0.00";

                var totalQuantity = 0m;
                var totalFreight = 0m;
                var totalFreightPerLiter = 0m;
                var totalVatPerLiter = 0m;
                var totalVatAmount = 0m;
                var totalGrossAmount = 0m;
                var totalAmountPaid = 0m;
                var totalBalance = 0m;
                var totalEwtAmount = 0m;
                var totalEwtAmountPaid = 0m;
                var totalEwtBalance = 0m;
                var totalCwVatAmount = 0m;
                var totalCwVatAmountPaid = 0m;
                var totalCwVatBalance = 0m;
                var totalDebitAmount = 0m;
                var totalCreditAmount = 0m;
                var repoCalculator = _unitOfWork.FilprideDeliveryReceipt;

                foreach (var groupByCustomer in salesInvoice.GroupBy(x => x.Customer))
                {
                    foreach (var si in groupByCustomer)
                    {
                        var isVatable = (si.CustomerOrderSlip?.VatType ?? SD.VatType_Vatable) == SD.VatType_Vatable;
                        var freight = si.DeliveryReceipt?.FreightAmount;
                        var grossAmount = si.Amount;
                        var siAmountIncludingDmCmAmount = si.Amount + si.DebitAmount - si.CreditAmount;
                        var netOfVat = isVatable
                            ? NetOfVatOrZero(siAmountIncludingDmCmAmount)
                            : siAmountIncludingDmCmAmount;
                        var vatAmount = isVatable ? VatAmountOrZero(netOfVat) : 0m;
                        var vatPerLiter = DivideOrZero(vatAmount, si.Quantity);
                        var ewtAmount = RoundToFour(si.CwtAmountPaid + si.CwtBalance);
                        var isEwtAmountPaid = RoundToFour(si.CwtAmountPaid);
                        var ewtBalance = RoundToFour(si.CwtBalance);
                        var cwvatAmount = RoundToFour(si.CwVatAmountPaid + si.CwVatBalance);
                        var isCwvatAmountPaid = RoundToFour(si.CwVatAmountPaid);
                        var cwvatBalance = RoundToFour(si.CwVatBalance);

                        worksheet.Cells[row, 1].Value = si.Customer?.CustomerCode;
                        worksheet.Cells[row, 2].Value = si.CustomerOrderSlip?.CustomerName ?? si.Customer?.CustomerName;
                        worksheet.Cells[row, 3].Value = si.CustomerOrderSlip?.CustomerType ?? si.Customer?.CustomerType;
                        worksheet.Cells[row, 4].Value = si.Terms;
                        worksheet.Cells[row, 5].Value = si.TransactionDate;
                        worksheet.Cells[row, 6].Value = si.DueDate;
                        worksheet.Cells[row, 7].Value = si.SalesInvoiceNo;
                        worksheet.Cells[row, 8].Value = si.DeliveryReceipt?.DeliveryReceiptNo;
                        worksheet.Cells[row, 9].Value = si.CustomerOrderSlip?.CustomerPoNo;
                        worksheet.Cells[row, 10].Value = si.CustomerOrderSlip?.CustomerOrderSlipNo;
                        worksheet.Cells[row, 11].Value = si.Remarks;
                        worksheet.Cells[row, 12].Value = si.CustomerOrderSlip?.ProductName;
                        worksheet.Cells[row, 13].Value = si.Quantity;
                        worksheet.Cells[row, 14].Value = si.Product?.ProductUnit;
                        worksheet.Cells[row, 15].Value = si.UnitPrice;
                        worksheet.Cells[row, 16].Value = freight;
                        worksheet.Cells[row, 17].Value = si.DeliveryReceipt?.Freight;
                        worksheet.Cells[row, 18].Value = vatPerLiter;
                        worksheet.Cells[row, 19].Value = vatAmount;
                        worksheet.Cells[row, 20].Value = grossAmount;
                        worksheet.Cells[row, 21].Value = si.DebitAmount;
                        worksheet.Cells[row, 22].Value = si.CreditAmount;
                        worksheet.Cells[row, 23].Value = si.AmountPaid;
                        worksheet.Cells[row, 24].Value = si.Balance;
                        worksheet.Cells[row, 25].Value = ewtAmount;
                        worksheet.Cells[row, 26].Value = isEwtAmountPaid;
                        worksheet.Cells[row, 27].Value = ewtBalance;
                        worksheet.Cells[row, 28].Value = cwvatAmount;
                        worksheet.Cells[row, 29].Value = isCwvatAmountPaid;
                        worksheet.Cells[row, 30].Value = cwvatBalance;

                        // Add void/cancel data — only for All or InvalidOnly
                        if (showVoidCancelColumns)
                        {
                            worksheet.Cells[row, 31].Value = si.VoidedBy;
                            worksheet.Cells[row, 32].Value = si.VoidedDate;
                            if (si.VoidedDate.HasValue)
                            {
                                worksheet.Cells[row, 32].Style.Numberformat.Format = "MMM/dd/yyyy";
                            }
                        }

                        worksheet.Cells[row, 5].Style.Numberformat.Format = "MMM/dd/yyyy";
                        worksheet.Cells[row, 6].Style.Numberformat.Format = "MMM/dd/yyyy";
                        worksheet.Cells[row, 13].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 21].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 22].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 23].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 24].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 25].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 26].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 27].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 28].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 29].Style.Numberformat.Format = currencyFormatTwoDecimal;
                        worksheet.Cells[row, 30].Style.Numberformat.Format = currencyFormatTwoDecimal;

                        row++;

                        totalQuantity += si.Quantity;
                        totalFreight += freight ?? 0m;
                        totalFreightPerLiter += si.DeliveryReceipt?.Freight ?? 0m;
                        totalVatAmount += vatAmount;
                        totalGrossAmount += grossAmount;
                        totalAmountPaid += si.AmountPaid;
                        totalBalance += si.Balance;
                        totalEwtAmount += ewtAmount;
                        totalEwtAmountPaid += isEwtAmountPaid;
                        totalEwtBalance += ewtBalance;
                        totalCwVatAmount += cwvatAmount;
                        totalCwVatAmountPaid += isCwvatAmountPaid;
                        totalCwVatBalance += cwvatBalance;
                        totalDebitAmount += si.DebitAmount;
                        totalCreditAmount += si.CreditAmount;
                    }
                    var subTotalQuantity = groupByCustomer.Sum(x => x.Quantity);

                    var isVatableSub = groupByCustomer.Select(x => x.CustomerOrderSlip?.VatType).FirstOrDefault();
                    var subTotalFreight = groupByCustomer.Sum(x => x.DeliveryReceipt?.FreightAmount) ?? 0m;
                    var subTotalFreightPerLiter = subTotalFreight != 0m && subTotalQuantity != 0m ? DivideOrZero(subTotalFreight, subTotalQuantity) : 0m;
                    var subTotalGrossAmount = groupByCustomer.Sum(x => x.Amount);
                    var subTotalBalanceIncludingDmCmAmount = groupByCustomer.Sum(x => x.Balance);
                    var subTotalNetOfVat = isVatableSub == SD.VatType_Vatable
                        ? NetOfVatOrZero(subTotalBalanceIncludingDmCmAmount)
                        : subTotalBalanceIncludingDmCmAmount;
                    var subTotalVatAmount = isVatableSub == SD.VatType_Vatable
                        ? VatAmountOrZero(subTotalNetOfVat)
                        : 0m;
                    var subTotalAmountPaid = groupByCustomer.Sum(x => x.AmountPaid);
                    var subTotalVatPerLiter = DivideOrZero(subTotalVatAmount, subTotalQuantity);
                    var subTotalEwtAmount = groupByCustomer.Sum(x => x.CwtAmountPaid + x.CwtBalance);
                    var isEwtAmountPaidSub = groupByCustomer.Sum(x => x.CwtAmountPaid);
                    var subTotalEwtBalance = groupByCustomer.Sum(x => x.CwtBalance);
                    var subTotalUnitPrice = DivideOrZero(subTotalBalanceIncludingDmCmAmount, subTotalQuantity);
                    var subTotalBalance = groupByCustomer.Sum(x => x.Balance);
                    var subTotalEwtAmountPaid = isEwtAmountPaidSub;
                    var subTotalCwVatAmount = groupByCustomer.Sum(x => x.CwVatAmountPaid + x.CwVatBalance);
                    var isCwVatAmountPaidSub = groupByCustomer.Sum(x => x.CwVatAmountPaid);
                    var subTotalCwVatBalance = groupByCustomer.Sum(x => x.CwVatBalance);

                    var subTotalDebitAmount = groupByCustomer.Sum(x => x.DebitAmount);
                    var subTotalCreditAmount = groupByCustomer.Sum(x => x.CreditAmount);

                    worksheet.Cells[row, 12].Value = "SUB TOTAL ";

                    worksheet.Cells[row, 13].Value = subTotalQuantity;
                    worksheet.Cells[row, 15].Value = subTotalUnitPrice;
                    worksheet.Cells[row, 16].Value = subTotalFreight;
                    worksheet.Cells[row, 17].Value = subTotalFreightPerLiter;
                    worksheet.Cells[row, 18].Value = subTotalVatPerLiter;
                    worksheet.Cells[row, 19].Value = subTotalVatAmount;
                    worksheet.Cells[row, 20].Value = subTotalGrossAmount;
                    worksheet.Cells[row, 21].Value = subTotalDebitAmount;
                    worksheet.Cells[row, 22].Value = subTotalCreditAmount;
                    worksheet.Cells[row, 23].Value = subTotalAmountPaid;
                    worksheet.Cells[row, 24].Value = subTotalBalance;
                    worksheet.Cells[row, 25].Value = subTotalEwtAmount;
                    worksheet.Cells[row, 26].Value = subTotalEwtAmountPaid;
                    worksheet.Cells[row, 27].Value = subTotalEwtBalance;
                    worksheet.Cells[row, 28].Value = subTotalCwVatAmount;
                    worksheet.Cells[row, 29].Value = isCwVatAmountPaidSub;
                    worksheet.Cells[row, 30].Value = subTotalCwVatBalance;

                    worksheet.Cells[row, 13].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 21].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 22].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 23].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 24].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 25].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 26].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 27].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 28].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 29].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 30].Style.Numberformat.Format = currencyFormatTwoDecimal;

                    // Apply style to sub-total row
                    int lastColumn = showVoidCancelColumns ? 32 : 30;
                    using (var range = worksheet.Cells[row, 1, row, lastColumn])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                    }

                    row++;
                }
                totalFreightPerLiter = totalFreight != 0 && totalQuantity != 0 ? DivideOrZero(totalFreight, totalQuantity) : 0m;
                totalVatPerLiter = DivideOrZero(totalVatAmount, totalQuantity);

                worksheet.Cells[row, 12].Value = "GRAND TOTAL ";

                worksheet.Cells[row, 13].Value = totalQuantity;
                worksheet.Cells[row, 15].Value = DivideOrZero(totalGrossAmount, totalQuantity);
                worksheet.Cells[row, 16].Value = totalFreight;
                worksheet.Cells[row, 17].Value = totalFreightPerLiter;
                worksheet.Cells[row, 18].Value = totalVatPerLiter;
                worksheet.Cells[row, 19].Value = totalVatAmount;
                worksheet.Cells[row, 20].Value = totalGrossAmount;
                worksheet.Cells[row, 21].Value = totalDebitAmount;
                worksheet.Cells[row, 22].Value = totalCreditAmount;
                worksheet.Cells[row, 23].Value = totalAmountPaid;
                worksheet.Cells[row, 24].Value = totalBalance;
                worksheet.Cells[row, 25].Value = totalEwtAmount;
                worksheet.Cells[row, 26].Value = totalEwtAmountPaid;
                worksheet.Cells[row, 27].Value = totalEwtBalance;
                worksheet.Cells[row, 28].Value = totalCwVatAmount;
                worksheet.Cells[row, 29].Value = totalCwVatAmountPaid;
                worksheet.Cells[row, 30].Value = totalCwVatBalance;

                worksheet.Cells[row, 13].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormat;
                worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 21].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 22].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 23].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 24].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 25].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 26].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 27].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 28].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 29].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 30].Style.Numberformat.Format = currencyFormatTwoDecimal;

                // Apply style to grand total row
                int grandTotalLastColumn = showVoidCancelColumns ? 32 : 30;
                using (var range = worksheet.Cells[row, 1, row, grandTotalLastColumn])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 12, row, grandTotalLastColumn])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate ar per customer report excel file", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var fileName = $"AR_Per_Customer_Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx";
                var stream = new MemoryStream();
                await package.SaveAsAsync(stream, cancellationToken);
                stream.Position = 0;
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate ar per customer report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(ArPerCustomer));
            }
        }

        #endregion

        [HttpGet]
        public IActionResult ServiceInvoiceReport()
        {
            return View();
        }

        #region -- Generate Service Invoice Report Excel File --

        public async Task<IActionResult> GenerateServiceInvoiceReportExcelFile(ViewModelBook model, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid)
            {
                TempData["warning"] = "Please input date range";
                return RedirectToAction(nameof(ServiceInvoiceReport));
            }

            try
            {
                var dateFrom = model.DateFrom;
                var dateTo = model.DateTo;
                var extractedBy = GetUserFullName();

                var statusFilter = NormalizeStatusFilter(model.StatusFilter);

                var serviceReport = await _unitOfWork.FilprideReport.GetServiceInvoiceReport(model.DateFrom, model.DateTo, statusFilter, cancellationToken);

                if (serviceReport.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(ServiceInvoiceReport));
                }
                // Create the Excel package
                using var package = new ExcelPackage();

                // Audit info columns — only for All or InvalidOnly
                bool showVoidCancelColumns = statusFilter != "ValidOnly";

                // Add a new worksheet to the Excel package
                var worksheet = package.Workbook.Worksheets.Add("ServiceReport");

                // Set the column headers
                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "SERVICE REPORT";
                mergedCells.Style.Font.Size = 13;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Status Filter:";
                worksheet.Cells["A6"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = GetStatusFilterLabel(statusFilter);
                worksheet.Cells["B6"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Transaction Date";
                worksheet.Cells["B7"].Value = "Customer Name";
                worksheet.Cells["C7"].Value = "Customer Address";
                worksheet.Cells["D7"].Value = "Customer TIN";
                worksheet.Cells["E7"].Value = "Service Invoice#";
                worksheet.Cells["F7"].Value = "Service";
                worksheet.Cells["G7"].Value = "Period";
                worksheet.Cells["H7"].Value = "Due Date";
                worksheet.Cells["I7"].Value = "G. Amount";
                worksheet.Cells["J7"].Value = "Amount Paid";
                worksheet.Cells["K7"].Value = "Payment Status";
                worksheet.Cells["L7"].Value = "Instructions";
                worksheet.Cells["M7"].Value = "Type";

                // Add void/cancel columns — only for All or InvalidOnly
                if (showVoidCancelColumns)
                {
                    worksheet.Cells["N7"].Value = "VOIDED BY";
                    worksheet.Cells["O7"].Value = "VOIDED DATE";
                }

                // Apply styling to the header row
                string headerEndColumn = showVoidCancelColumns ? "O7" : "M7";
                using (var range = worksheet.Cells[$"A7:{headerEndColumn}"])
                {
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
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
                string currencyFormatTwoDecimal = "#,##0.00";

                var totalAmount = 0m;
                var totalAmountPaid = 0m;

                foreach (var sv in serviceReport)
                {
                    worksheet.Cells[row, 1].Value = sv.CreatedDate;
                    worksheet.Cells[row, 2].Value = sv.CustomerName;
                    worksheet.Cells[row, 3].Value = sv.CustomerAddress;
                    worksheet.Cells[row, 4].Value = sv.CustomerTin;
                    worksheet.Cells[row, 5].Value = sv.ServiceInvoiceNo;
                    worksheet.Cells[row, 6].Value = sv.ServiceName;
                    worksheet.Cells[row, 7].Value = sv.Period;
                    worksheet.Cells[row, 8].Value = sv.DueDate;
                    worksheet.Cells[row, 9].Value = sv.Total;
                    worksheet.Cells[row, 10].Value = sv.AmountPaid;
                    worksheet.Cells[row, 11].Value = sv.PaymentStatus;
                    worksheet.Cells[row, 12].Value = sv.Instructions;
                    worksheet.Cells[row, 13].Value = sv.Type;

                    // Add void/cancel data — only for All or InvalidOnly
                    if (showVoidCancelColumns)
                    {
                        worksheet.Cells[row, 14].Value = sv.VoidedBy;
                        worksheet.Cells[row, 15].Value = sv.VoidedDate;
                        if (sv.VoidedDate.HasValue)
                        {
                            worksheet.Cells[row, 15].Style.Numberformat.Format = "MMM/dd/yyyy";
                        }
                    }

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 7].Style.Numberformat.Format = "MMM yyyy";
                    worksheet.Cells[row, 8].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormatTwoDecimal;

                    totalAmount += sv.Total;
                    totalAmountPaid += sv.AmountPaid;
                    row++;
                }

                worksheet.Cells[row, 8].Value = "Total ";
                worksheet.Cells[row, 9].Value = totalAmount;
                worksheet.Cells[row, 10].Value = totalAmountPaid;

                worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormatTwoDecimal;

                // Apply style to subtotal row
                int lastColumn = showVoidCancelColumns ? 15 : 13;
                using (var range = worksheet.Cells[row, 1, row, lastColumn])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 8, row, lastColumn])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 3);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate service invoice report excel file", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var fileName = $"Service_Invoice_Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx";
                var stream = new MemoryStream();
                await package.SaveAsAsync(stream, cancellationToken);
                stream.Position = 0;
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate dispatch report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(ServiceInvoiceReport));
            }
        }

        #endregion

        [HttpGet]
        public IActionResult SalesInvoiceReport()
        {
            return View();
        }

        #region -- Generated Sales Invoice Report as Excel File (Legacy - Pre Oct 2024) --

        public async Task<IActionResult> GenerateSalesInvoiceReportExcelFile(
            DateOnly dateFrom,
            DateOnly dateTo,
            string? statusFilter,
            CancellationToken cancellationToken)
        {
            try
            {
                var extractedBy = GetUserFullName();

                var normalizedStatusFilter = NormalizeStatusFilter(statusFilter);

                var salesReport = await _unitOfWork.FilprideReport
                    .GetSalesInvoiceReport(dateFrom, dateTo, normalizedStatusFilter, cancellationToken);

                if (salesReport.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(SalesReport));
                }

                var totalQuantity = salesReport.Sum(s => s.Quantity);
                var totalAmount = salesReport.Sum(s => s.Amount);

                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("SalesInvoiceReport");

                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "SALES INVOICE REPORT";
                mergedCells.Style.Font.Size = 13;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Status Filter:";
                worksheet.Cells["A6"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = GetStatusFilterLabel(normalizedStatusFilter);
                worksheet.Cells["B6"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                worksheet.Cells["A7"].Value = "Date Delivered";
                worksheet.Cells["B7"].Value = "Customer Name";
                worksheet.Cells["C7"].Value = "Segment";
                worksheet.Cells["D7"].Value = "Specialist";
                worksheet.Cells["E7"].Value = "SI No.";
                worksheet.Cells["F7"].Value = "COS #";
                worksheet.Cells["G7"].Value = "OTC COS #";
                worksheet.Cells["H7"].Value = "DR #";
                worksheet.Cells["I7"].Value = "OTC DR #";
                worksheet.Cells["J7"].Value = "PO #";
                worksheet.Cells["K7"].Value = "IS PO #";
                worksheet.Cells["L7"].Value = "Delivery Option";
                worksheet.Cells["M7"].Value = "Items";
                worksheet.Cells["N7"].Value = "Quantity";
                worksheet.Cells["O7"].Value = "Freight";
                worksheet.Cells["P7"].Value = "Sales G. VAT";
                worksheet.Cells["Q7"].Value = "VAT";
                worksheet.Cells["R7"].Value = "Sales N. VAT";
                worksheet.Cells["S7"].Value = "Freight N. VAT";
                worksheet.Cells["T7"].Value = "Commission";
                worksheet.Cells["U7"].Value = "Commissionee";
                worksheet.Cells["V7"].Value = "Remarks";

                var showVoidCancelColumns = normalizedStatusFilter != "ValidOnly";
                if (showVoidCancelColumns)
                {
                    worksheet.Cells["W7"].Value = "VOIDED BY";
                    worksheet.Cells["X7"].Value = "VOIDED DATE";
                }

                string headerEndColumn = showVoidCancelColumns ? "X7" : "V7";
                using (var range = worksheet.Cells[$"A7:{headerEndColumn}"])
                {
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                int row = 8;
                string currencyFormat = "#,##0.0000";
                string currencyFormatTwoDecimal = "#,##0.00";

                var totalFreightAmount = 0m;
                var totalSalesNetOfVat = 0m;
                var totalFreightNetOfVat = 0m;
                var totalCommissionRate = 0m;
                var totalVat = 0m;

                foreach (var dr in salesReport)
                {
                    var poNumbers = string.Join(", ", dr.DeliveryReceipt?.Details
                        .Where(detail => detail.PurchaseOrder != null)
                        .Select(detail => detail.PurchaseOrder!.PurchaseOrderNo)
                        .Where(value => !string.IsNullOrWhiteSpace(value))
                        .Distinct(StringComparer.OrdinalIgnoreCase) ?? []);
                    var oldPoNumbers = string.Join(", ", dr.DeliveryReceipt?.Details
                        .Where(detail => detail.PurchaseOrder != null)
                        .Select(detail => detail.PurchaseOrder!.OldPoNo)
                        .Where(value => !string.IsNullOrWhiteSpace(value))
                        .Distinct(StringComparer.OrdinalIgnoreCase) ?? []);
                    var quantity = dr.Quantity;
                    var freightAmount = dr.DeliveryReceipt?.FreightAmount ?? 0m;
                    var segment = dr.Amount;
                    var salesNetOfVat = NetOfVatOrZero(segment);
                    var vat = VatAmountOrZero(salesNetOfVat);
                    var freightNetOfVat = NetOfVatOrZero(freightAmount);

                    worksheet.Cells[row, 1].Value = dr.TransactionDate;
                    worksheet.Cells[row, 2].Value = dr.Customer?.CustomerName;
                    worksheet.Cells[row, 3].Value = dr.Customer?.CustomerType;
                    worksheet.Cells[row, 4].Value = dr.CustomerOrderSlip?.AccountSpecialist;
                    worksheet.Cells[row, 5].Value = dr.SalesInvoiceNo;
                    worksheet.Cells[row, 6].Value = dr.DeliveryReceipt?.CustomerOrderSlip?.CustomerOrderSlipNo;
                    worksheet.Cells[row, 7].Value = dr.DeliveryReceipt?.CustomerOrderSlip?.OldCosNo;
                    worksheet.Cells[row, 8].Value = dr.DeliveryReceipt?.DeliveryReceiptNo;
                    worksheet.Cells[row, 9].Value = dr.DeliveryReceipt?.ManualDrNo;
                    worksheet.Cells[row, 10].Value = !string.IsNullOrWhiteSpace(poNumbers) ? poNumbers : dr.PurchaseOrder?.PurchaseOrderNo;
                    worksheet.Cells[row, 11].Value = !string.IsNullOrWhiteSpace(oldPoNumbers) ? oldPoNumbers : dr.PurchaseOrder?.OldPoNo;
                    worksheet.Cells[row, 12].Value = dr.DeliveryReceipt?.CustomerOrderSlip?.DeliveryOption;
                    worksheet.Cells[row, 13].Value = dr.Product?.ProductName;
                    worksheet.Cells[row, 14].Value = quantity;
                    worksheet.Cells[row, 15].Value = freightAmount;
                    worksheet.Cells[row, 16].Value = segment;
                    worksheet.Cells[row, 17].Value = vat;
                    worksheet.Cells[row, 18].Value = salesNetOfVat;
                    worksheet.Cells[row, 19].Value = freightNetOfVat;
                    worksheet.Cells[row, 20].Value = dr.DeliveryReceipt?.CustomerOrderSlip?.CommissionRate;
                    worksheet.Cells[row, 21].Value = dr.DeliveryReceipt?.CustomerOrderSlip?.CommissioneeName;
                    worksheet.Cells[row, 22].Value = dr.Remarks;

                    if (showVoidCancelColumns)
                    {
                        worksheet.Cells[row, 23].Value = dr.VoidedBy;
                        worksheet.Cells[row, 24].Value = dr.VoidedDate;
                        if (dr.VoidedDate.HasValue)
                        {
                            worksheet.Cells[row, 24].Style.Numberformat.Format = "MMM/dd/yyyy";
                        }
                    }

                    worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                    worksheet.Cells[row, 14].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormatTwoDecimal;
                    worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormat;

                    row++;

                    totalFreightAmount += freightAmount;
                    totalVat += vat;
                    totalSalesNetOfVat += salesNetOfVat;
                    totalFreightNetOfVat += freightNetOfVat;
                    totalCommissionRate += dr.DeliveryReceipt?.CustomerOrderSlip?.CommissionRate ?? 0m;
                }

                worksheet.Cells[row, 13].Value = "Total ";
                worksheet.Cells[row, 14].Value = totalQuantity;
                worksheet.Cells[row, 15].Value = totalFreightAmount;
                worksheet.Cells[row, 16].Value = totalAmount;
                worksheet.Cells[row, 17].Value = totalVat;
                worksheet.Cells[row, 18].Value = totalSalesNetOfVat;
                worksheet.Cells[row, 19].Value = totalFreightNetOfVat;
                worksheet.Cells[row, 20].Value = totalCommissionRate;

                worksheet.Cells[row, 14].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 15].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 16].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 17].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 18].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 19].Style.Numberformat.Format = currencyFormatTwoDecimal;
                worksheet.Cells[row, 20].Style.Numberformat.Format = currencyFormat;

                int lastColumn = showVoidCancelColumns ? 24 : 22;
                using (var range = worksheet.Cells[row, 1, row, lastColumn])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(172, 185, 202));
                }

                using (var range = worksheet.Cells[row, 13, row, lastColumn])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                }

                worksheet.View.FreezePanes(8, 3);
                worksheet.Cells.AutoFitColumns();

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate sales invoice report excel file", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);
                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"SalesInvoiceReport_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate sales invoice report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(SalesReport));
            }
        }

        #endregion

        public IActionResult OtcFuelSalesReport()
        {
            return View();
        }

        #region -- Generate Fuel Sales Report Excel File --

        public async Task<IActionResult> GenerateOtcFuelSalesReportExcelFile(ViewModelBook model, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                TempData["error"] = "Please input date range";
                return RedirectToAction(nameof(OtcFuelSalesReport));
            }

            try
            {
                var dateFrom = model.DateFrom;
                var dateTo = model.DateTo;

                // fetch sales report
                var salesReport = await _unitOfWork.FilprideReport
                    .GetSalesReport(model.DateFrom, model.DateTo, cancellationToken: cancellationToken);

                // check if there is no record
                if (salesReport.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(OtcFuelSalesReport));
                }

                // Create the Excel package
                using var package = new ExcelPackage();

                #region == Product worksheets ==

                var groupedByProductReport = salesReport
                    .OrderBy(sr => sr.DeliveryReceipt.CustomerOrderSlip?.ProductName)
                    .GroupBy(sr => sr.DeliveryReceipt.CustomerOrderSlip?.ProductName);

                foreach (var productReport in groupedByProductReport)
                {
                    var productName = productReport.First().DeliveryReceipt.CustomerOrderSlip?.ProductName;

                    var worksheet = package.Workbook.Worksheets.Add(productName);

                    #region == Header Contents and Formatting ==

                    var mergedCells = worksheet.Cells["A1:B1"];
                    mergedCells.Merge = true;
                    mergedCells.Value = productName;
                    mergedCells.Style.Font.Bold = true;
                    mergedCells.Style.Font.Size = 15;
                    mergedCells.Style.Font.Name = "Tahoma";
                    mergedCells.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                    worksheet.Row(1).Height = 20;

                    worksheet.Cells["A2"].Value = "Sales Report Per Total";
                    worksheet.Cells["A3"].Value = "Period Covered";
                    worksheet.Cells["A4"].Value = "Date From:";
                    worksheet.Cells["A5"].Value = "Date To:";
                    worksheet.Cells["A6"].Value = "Date and Time Generated: ";

                    worksheet.Cells["B4"].Value = $"{dateFrom}";
                    worksheet.Cells["B5"].Value = $"{dateTo}";
                    worksheet.Cells["B6"].Value = DateTimeHelper.GetCurrentPhilippineTime();

                    worksheet.Cells["B6"].Style.Numberformat.Format = "mm/dd/yyyy hh:mm:ss AM/PM";
                    worksheet.Cells["B6"].Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                    worksheet.Cells["A1:B5"].Style.Font.Name = "Tahoma";
                    worksheet.Cells["A2:B5"].Style.Font.Size = 11;

                    #endregion == Header Contents and Formatting ==

                    #region == Column Names ==
                    worksheet.Cells["A8"].Value = "DATE";
                    worksheet.Cells["B8"].Value = "ACCOUNT NAME";
                    worksheet.Cells["C8"].Value = "ACCT TYPE";
                    worksheet.Cells["D8"].Value = "COS #";
                    worksheet.Cells["E8"].Value = "OTC COS #";
                    worksheet.Cells["F8"].Value = "DR #";
                    worksheet.Cells["G8"].Value = "OTC DR #";
                    worksheet.Cells["H8"].Value = "ITEMS";
                    worksheet.Cells["I8"].Value = "VOLUME";
                    worksheet.Cells["J8"].Value = "TOTAL";
                    worksheet.Cells["K8"].Value = "REMARKS";
                    #endregion == Column Names ==

                    #region == Initialize condition variables ==
                    int row = 9;
                    string currencyFormat = "#,##0.00";
                    var grandTotalVolume = 0m;
                    var grandTotalAmount = 0m;
                    #endregion

                    var groupedByCustomer = productReport
                        .OrderBy(pr => pr.DeliveryReceipt.CustomerOrderSlip!.CustomerName)
                        .GroupBy(pr => pr.DeliveryReceipt.CustomerOrderSlip!.CustomerName);

                    foreach (var customer in groupedByCustomer)
                    {
                        var sortedByDateCustomer = customer
                            .OrderBy(c => c.DeliveryReceipt.DeliveredDate)
                            .ToList();

                        decimal totalVolume = 0m;
                        decimal totalAmount = 0m;

                        foreach (var transaction in sortedByDateCustomer)
                        {
                            #region -- Assign Values to Cells --

                            worksheet.Cells[row, 1].Value = transaction.DeliveryReceipt.DeliveredDate; // Date
                            worksheet.Cells[row, 2].Value = transaction.DeliveryReceipt.CustomerOrderSlip!.CustomerName; // Account Name
                            worksheet.Cells[row, 3].Value = transaction.DeliveryReceipt.CustomerOrderSlip!.CustomerType; // Account Type
                            worksheet.Cells[row, 4].Value = transaction.DeliveryReceipt.CustomerOrderSlip?.CustomerOrderSlipNo; // New COS #
                            worksheet.Cells[row, 5].Value = transaction.DeliveryReceipt.CustomerOrderSlip?.OldCosNo; // Old COS #
                            worksheet.Cells[row, 6].Value = transaction.DeliveryReceipt.DeliveryReceiptNo; // New DR #
                            worksheet.Cells[row, 7].Value = transaction.DeliveryReceipt.ManualDrNo; // Old DR #
                            worksheet.Cells[row, 8].Value = transaction.DeliveryReceipt.CustomerOrderSlip!.ProductName; // Items
                            worksheet.Cells[row, 9].Value = transaction.DeliveryReceipt.Quantity; // Volume
                            worksheet.Cells[row, 10].Value = transaction.DeliveryReceipt.TotalAmount; // Total
                            worksheet.Cells[row, 11].Value = transaction.DeliveryReceipt.Remarks; // Remarks

                            #endregion -- Assign Values to Cells --

                            // increment totals and format it
                            totalVolume += transaction.DeliveryReceipt.Quantity;
                            totalAmount += transaction.DeliveryReceipt.TotalAmount;

                            // format cells with number
                            worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                            worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                            worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;

                            row++;
                        }

                        // put total at the bottom of customer list
                        worksheet.Cells[row, 9].Value = totalVolume;
                        worksheet.Cells[row, 10].Value = totalAmount;

                        //format total
                        worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;

                        // additional formatting for the subtotal
                        using (var range = worksheet.Cells[row, 9, row, 10])
                        {
                            range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                            range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                            range.Style.Font.Bold = true;
                            range.Style.Font.Size = 12;
                            range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                            range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                        }

                        grandTotalVolume += totalVolume;
                        grandTotalAmount += totalAmount;

                        row++;

                    }

                    row++;

                    worksheet.Cells[row, 8].Value = "Grand Total:";

                    // put total at the bottom of customer list
                    worksheet.Cells[row, 9].Value = grandTotalVolume;
                    worksheet.Cells[row, 10].Value = grandTotalAmount;

                    //format total
                    worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;

                    // additional formatting for the subtotal
                    using (var range = worksheet.Cells[row, 9, row, 10])
                    {
                        range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                        range.Style.Font.Bold = true;
                        range.Style.Font.Size = 12;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                    }

                    using (var range = worksheet.Cells[$"A9:H{row}"])
                    {
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    }
                    using (var range = worksheet.Cells[$"A9:K{row}"])
                    {
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    }

                    // table header
                    using (var range = worksheet.Cells["A7:K7"])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                        range.Style.Border.Top.Style = ExcelBorderStyle.Thick;
                    }

                    using (var range = worksheet.Cells["A8:K8"])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                        range.Style.Border.Bottom.Style = ExcelBorderStyle.Thick;
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    }

                    // Auto-fit columns for better readability
                    worksheet.Cells.AutoFitColumns();
                    worksheet.View.FreezePanes(9, 1);
                }

                #endregion == Product worksheets ==

                #region == Comparison worksheet ==

                if (true)
                {
                    var worksheet = package.Workbook.Worksheets.Add("COMPARISON");

                    #region == Header Contents and Formatting ==

                    var mergedCells = worksheet.Cells["A1:B1"];
                    mergedCells.Merge = true;
                    mergedCells.Value = "Comparison";
                    mergedCells.Style.Font.Bold = true;
                    mergedCells.Style.Font.Size = 15;
                    mergedCells.Style.Font.Name = "Tahoma";
                    mergedCells.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                    worksheet.Row(1).Height = 20;

                    worksheet.Cells["A2"].Value = "Sales Report Per Total";
                    worksheet.Cells["A3"].Value = "Period Covered";
                    worksheet.Cells["A4"].Value = "Date From:";
                    worksheet.Cells["A5"].Value = "Date To:";

                    worksheet.Cells["B4"].Value = $"{dateFrom}";
                    worksheet.Cells["B5"].Value = $"{dateTo}";

                    worksheet.Cells["A1:B5"].Style.Font.Name = "Tahoma";
                    worksheet.Cells["A2:B5"].Style.Font.Size = 11;

                    #endregion == Header Contents and Formatting ==

                    #region == Column Names ==
                    worksheet.Cells["A8"].Value = "DATE";
                    worksheet.Cells["B8"].Value = "ACCOUNT NAME";
                    worksheet.Cells["C8"].Value = "ACCT TYPE";
                    worksheet.Cells["D8"].Value = "COS #";
                    worksheet.Cells["E8"].Value = "OTC COS #";
                    worksheet.Cells["F8"].Value = "DR #";
                    worksheet.Cells["G8"].Value = "OTC DR #";
                    worksheet.Cells["H8"].Value = "ITEMS";
                    worksheet.Cells["I8"].Value = "VOLUME";
                    worksheet.Cells["J8"].Value = "TOTAL";
                    worksheet.Cells["K8"].Value = "REMARKS";
                    #endregion == Column Names ==

                    #region == Initialize condition variables ==
                    int row = 9;
                    string currencyFormat = "#,##0.00";
                    var grandTotalVolume = 0m;
                    var grandTotalAmount = 0m;
                    #endregion

                    groupedByProductReport = salesReport
                        .OrderBy(sr => sr.DeliveryReceipt.CustomerOrderSlip!.ProductName)
                        .ThenBy(sr => sr.DeliveryReceipt.Customer!.CustomerName)
                        .ThenBy(sr => sr.DeliveryReceipt.DeliveredDate)
                        .GroupBy(sr => sr.DeliveryReceipt.CustomerOrderSlip!.ProductName);

                    // shows by product
                    foreach (var product in groupedByProductReport)
                    {
                        decimal totalVolume = 0m;
                        decimal totalAmount = 0m;

                        foreach (var transaction in product)
                        {
                            #region -- Assign Values to Cells --

                            worksheet.Cells[row, 1].Value = transaction.DeliveryReceipt.DeliveredDate; // Date
                            worksheet.Cells[row, 2].Value = transaction.DeliveryReceipt.CustomerOrderSlip!.CustomerName; // Account Name
                            worksheet.Cells[row, 3].Value = transaction.DeliveryReceipt.CustomerOrderSlip!.CustomerType; // Account Type
                            worksheet.Cells[row, 4].Value = transaction.DeliveryReceipt.CustomerOrderSlip?.CustomerOrderSlipNo; // New COS #
                            worksheet.Cells[row, 5].Value = transaction.DeliveryReceipt.CustomerOrderSlip?.OldCosNo; // Old COS #
                            worksheet.Cells[row, 6].Value = transaction.DeliveryReceipt.DeliveryReceiptNo; // New DR #
                            worksheet.Cells[row, 7].Value = transaction.DeliveryReceipt.ManualDrNo; // Old DR #
                            worksheet.Cells[row, 8].Value = transaction.DeliveryReceipt.CustomerOrderSlip!.ProductName; // Items
                            worksheet.Cells[row, 9].Value = transaction.DeliveryReceipt.Quantity; // Volume
                            worksheet.Cells[row, 10].Value = transaction.DeliveryReceipt.TotalAmount; // Total
                            worksheet.Cells[row, 11].Value = transaction.DeliveryReceipt.Remarks; // Remarks

                            #endregion -- Assign Values to Cells --

                            // increment totals
                            totalVolume += transaction.DeliveryReceipt.Quantity;
                            totalAmount += transaction.DeliveryReceipt.TotalAmount;

                            // format cells with number
                            worksheet.Cells[row, 1].Style.Numberformat.Format = "MMM/dd/yyyy";
                            worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                            worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;

                            row++;
                        }

                        // put total at the bottom of customer list
                        worksheet.Cells[row, 9].Value = totalVolume;
                        worksheet.Cells[row, 10].Value = totalAmount;

                        //format total
                        worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                        worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;

                        // additional formatting for the subtotal
                        using (var range = worksheet.Cells[row, 9, row, 10])
                        {
                            range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                            range.Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                            range.Style.Font.Bold = true;
                            range.Style.Font.Size = 12;
                            range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                            range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                        }

                        // incrementing for grand total
                        grandTotalVolume += totalVolume;
                        grandTotalAmount += totalAmount;

                        row++;
                    }

                    row++;

                    #region == Grandtotal ==
                    // showing grand total
                    worksheet.Cells[row, 8].Value = "Grand Total:";
                    worksheet.Cells[row, 9].Value = grandTotalVolume;
                    worksheet.Cells[row, 10].Value = grandTotalAmount;

                    //format gran total
                    worksheet.Cells[row, 9].Style.Numberformat.Format = currencyFormat;
                    worksheet.Cells[row, 10].Style.Numberformat.Format = currencyFormat;

                    // additional formatting for the grand total
                    using (var range = worksheet.Cells[row, 9, row, 10])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Font.Size = 12;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                    }

                    using (var range = worksheet.Cells["A7:K7"])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                        range.Style.Border.Top.Style = ExcelBorderStyle.Thick;
                    }

                    using (var range = worksheet.Cells["A8:K8"])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.LightGray);
                        range.Style.Border.Bottom.Style = ExcelBorderStyle.Thick;
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    }

                    // Auto-fit columns for better readability
                    worksheet.Cells.AutoFitColumns();
                    worksheet.View.FreezePanes(9, 1);

                    #endregion == Grandtotal ==
                }

                #endregion == Comparison worksheet ==

                #region == Month to Date Sales ==

                if (true)
                {
                    var worksheet = package.Workbook.Worksheets.Add("MONTH TO DATE SALES REPORT");

                    #region == Header Contents and Formatting ==

                    var mergedCells = worksheet.Cells["A1:F1"];
                    mergedCells.Merge = true;
                    mergedCells.Value = "MONTH TO DATE SALES REPORT";
                    mergedCells.Style.Font.Bold = true;
                    mergedCells.Style.Font.Size = 18;
                    mergedCells.Style.Font.Name = "Aptos Narrow";
                    mergedCells.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
                    mergedCells.Style.HorizontalAlignment = ExcelHorizontalAlignment.Left;
                    worksheet.Row(1).Height = 24;

                    #endregion == Header Contents and Formatting ==

                    int row = 3;
                    bool isStation = true;
                    var productList = GetOrderedProductNames(
                        salesReport,
                        sr => sr.DeliveryReceipt.CustomerOrderSlip!.ProductName);

                    var groupByCustomerType = salesReport
                        .OrderBy(sr => sr.DeliveryReceipt.CustomerOrderSlip!.CustomerType)
                        .GroupBy(sr => sr.DeliveryReceipt.CustomerOrderSlip!.CustomerType)
                        .OrderBy(g => g.Key != "Retail")
                        .ThenBy(g => g.Key);

                    #region == Contents ==

                    foreach (var ct in groupByCustomerType)
                    {
                        worksheet.Cells[row, 1].Value = ct.First().DeliveryReceipt.CustomerOrderSlip!.CustomerType;
                        worksheet.Cells[row, 1].Style.Font.Bold = true;
                        worksheet.Cells[row, 1].Style.Font.Italic = true;
                        worksheet.Cells[row, 1].Style.Font.Size = 18;

                        row++;
                        worksheet.Cells[row, 1].Value = isStation ? "STATION" : "ACCOUNTS";

                        var detailStartColumn = 2;
                        foreach (var productName in productList)
                        {
                            worksheet.Cells[row, detailStartColumn].Value = productName;
                            worksheet.Cells[row, detailStartColumn + 1].Value = "AMOUNT";
                            detailStartColumn += 2;
                        }

                        var detailTotalQuantityColumn = detailStartColumn;
                        var detailTotalAmountColumn = detailStartColumn + 1;
                        worksheet.Cells[row, detailTotalQuantityColumn].Value = "TOTAL";
                        worksheet.Cells[row, detailTotalAmountColumn].Value = "AMOUNT";

                        using (var range = worksheet.Cells[row, 1, row, detailTotalAmountColumn])
                        {
                            range.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                            range.Style.Font.Bold = true;
                            range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                            range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                            range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                        }

                        var rowToResize = row;
                        row++;

                        var groupByCustomerName = ct
                            .OrderBy(sr => sr.DeliveryReceipt.CustomerOrderSlip!.CustomerName)
                            .GroupBy(sr => sr.DeliveryReceipt.CustomerOrderSlip!.CustomerName);

                        foreach (var customerGroup in groupByCustomerName)
                        {
                            worksheet.Cells[row, 1].Value = customerGroup.First().DeliveryReceipt.CustomerOrderSlip!.CustomerName;
                            worksheet.Cells[row, 1].Style.Font.Bold = true;

                            var detailColumn = 2;
                            foreach (var productName in productList)
                            {
                                worksheet.Cells[row, detailColumn].Value = SumQuantityByProduct(
                                    customerGroup,
                                    productName,
                                    cg => cg.DeliveryReceipt.CustomerOrderSlip!.ProductName,
                                    cg => cg.DeliveryReceipt.Quantity);
                                worksheet.Cells[row, detailColumn + 1].Value = SumAmountByProduct(
                                    customerGroup,
                                    productName,
                                    cg => cg.DeliveryReceipt.CustomerOrderSlip!.ProductName,
                                    cg => cg.DeliveryReceipt.TotalAmount);
                                detailColumn += 2;
                            }

                            worksheet.Cells[row, detailTotalQuantityColumn].Value = customerGroup
                                .Sum(cg => cg.DeliveryReceipt.Quantity);
                            worksheet.Cells[row, detailTotalAmountColumn].Value = customerGroup
                                .Sum(cg => cg.DeliveryReceipt.TotalAmount);

                            worksheet.Cells[row, 2, row, detailTotalAmountColumn].Style.Numberformat.Format = "#,##0.00";

                            row++;
                        }

                        worksheet.Cells[row, 1].Value = "Total";
                        var totalDetailColumn = 2;
                        foreach (var productName in productList)
                        {
                            worksheet.Cells[row, totalDetailColumn].Value = SumQuantityByProduct(
                                ct,
                                productName,
                                si => si.DeliveryReceipt.CustomerOrderSlip!.ProductName,
                                si => si.DeliveryReceipt.Quantity);
                            worksheet.Cells[row, totalDetailColumn + 1].Value = SumAmountByProduct(
                                ct,
                                productName,
                                si => si.DeliveryReceipt.CustomerOrderSlip!.ProductName,
                                si => si.DeliveryReceipt.TotalAmount);
                            totalDetailColumn += 2;
                        }

                        worksheet.Cells[row, detailTotalQuantityColumn].Value = ct
                            .Sum(si => si.DeliveryReceipt.Quantity);
                        worksheet.Cells[row, detailTotalAmountColumn].Value = ct
                            .Sum(si => si.DeliveryReceipt.TotalAmount);

                        var tillRowToResize = row;
                        worksheet.Cells[rowToResize, 1, tillRowToResize, detailTotalAmountColumn].Style.Font.Size = 10;

                        using (var range = worksheet.Cells[row, 1, row, detailTotalAmountColumn])
                        {
                            range.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                            range.Style.Font.Bold = true;
                            range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                            range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                            range.Style.Numberformat.Format = "#,##0.00";
                        }

                        row += 2;
                        isStation = false;
                    }

                    #endregion == Contents ==

                    worksheet.Cells[row, 1].Value = "Grand Total";
                    var grandTotalDetailColumn = 2;
                    foreach (var productName in productList)
                    {
                        worksheet.Cells[row, grandTotalDetailColumn].Value = SumQuantityByProduct(
                            salesReport,
                            productName,
                            si => si.DeliveryReceipt.CustomerOrderSlip!.ProductName,
                            si => si.DeliveryReceipt.Quantity);
                        worksheet.Cells[row, grandTotalDetailColumn + 1].Value = SumAmountByProduct(
                            salesReport,
                            productName,
                            si => si.DeliveryReceipt.CustomerOrderSlip!.ProductName,
                            si => si.DeliveryReceipt.TotalAmount);
                        grandTotalDetailColumn += 2;
                    }

                    worksheet.Cells[row, grandTotalDetailColumn].Value = salesReport
                        .Sum(si => si.DeliveryReceipt.Quantity);
                    worksheet.Cells[row, grandTotalDetailColumn + 1].Value = salesReport
                        .Sum(si => si.DeliveryReceipt.TotalAmount);

                    using (var range = worksheet.Cells[row, 1, row, grandTotalDetailColumn + 1])
                    {
                        range.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                        range.Style.Numberformat.Format = "#,##0.00";
                    }

                    row += 2;

                    var summaryRowStart = row;

                    // summary column names
                    var summaryProductColumn = 2;
                    foreach (var productName in productList)
                    {
                        worksheet.Cells[row, summaryProductColumn].Value = productName;
                        summaryProductColumn++;
                    }

                    var summaryTotalColumn = summaryProductColumn;
                    worksheet.Cells[row, summaryTotalColumn].Value = "TOTAL";

                    // summary columns names styling
                    using (var range = worksheet.Cells[row, 2, row, summaryTotalColumn])
                    {
                        range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                        range.Style.Font.Bold = true;
                        range.Style.Font.Italic = true;
                    }

                    row++;

                    // summary values
                    foreach (var typeGroup in groupByCustomerType)
                    {
                        worksheet.Cells[row, 1].Value = typeGroup.First().DeliveryReceipt.CustomerOrderSlip!.CustomerType;
                        worksheet.Cells[row, 1].Style.Font.Italic = true;
                        worksheet.Cells[row, 1].Style.Font.Bold = true;

                        var summaryValueColumn = 2;
                        foreach (var productName in productList)
                        {
                            worksheet.Cells[row, summaryValueColumn].Value = SumQuantityByProduct(
                                typeGroup,
                                productName,
                                tg => tg.DeliveryReceipt.CustomerOrderSlip!.ProductName,
                                tg => tg.DeliveryReceipt.Quantity);
                            summaryValueColumn++;
                        }

                        worksheet.Cells[row, summaryTotalColumn].Value = typeGroup
                            .Sum(tg => tg.DeliveryReceipt.Quantity);
                        row++;
                    }

                    // merge cells of "total" label
                    using (var range = worksheet.Cells[row, 1, row, summaryTotalColumn - 1])
                    {
                        range.Merge = true;
                        range.Value = "Total:";
                        range.Style.Border.BorderAround(ExcelBorderStyle.Thin);
                        range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Right;
                    }

                    // styling total value
                    worksheet.Cells[row, summaryTotalColumn].Value = salesReport.Sum(si => si.DeliveryReceipt.Quantity);
                    worksheet.Cells[row, summaryTotalColumn].Style.Border.Bottom.Style = ExcelBorderStyle.Double;
                    worksheet.Cells[row, summaryTotalColumn].Style.Fill.PatternType = ExcelFillStyle.Solid;
                    worksheet.Cells[row, summaryTotalColumn].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(204, 156, 252));
                    worksheet.Cells[row, summaryTotalColumn].Style.Font.Bold = true;

                    var summaryRowEnd = row;

                    // range for the summary
                    using (var range = worksheet.Cells[summaryRowStart, 1, summaryRowEnd, summaryTotalColumn])
                    {
                        range.Style.Font.Name = "Aptos Narrow";
                        range.Style.Font.Size = 14;
                        range.Style.Numberformat.Format = "#,##0.00";
                        range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                        range.Style.Border.BorderAround(ExcelBorderStyle.Medium);
                    }

                    worksheet.Cells.AutoFitColumns();

                    for (int col = 2; col <= summaryTotalColumn; col++)
                    {
                        worksheet.Column(col).Width = 20;
                    }

                }

                #endregion == Month to Date Sales ==

                var excelBytes = await package.GetAsByteArrayAsync(cancellationToken);

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"OTC Fuel Sales Report_{DateTime.UtcNow.AddHours(8):yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(OtcFuelSalesReport));
            }
        }

        #endregion

        public IActionResult CosSummaryReport()
        {
            return View();
        }

        #region -- Generate Cos Summary Report Excel File --

        public async Task<IActionResult> GenerateCosSummaryReportExcelFile(ViewModelBook model, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid)
            {
                TempData["warning"] = "Please input date range";
                return RedirectToAction(nameof(CosSummaryReport));
            }

            try
            {
                var dateFrom = model.DateFrom;
                var dateTo = model.DateTo;
                var extractedBy = GetUserFullName();

                var statusFilter = NormalizeStatusFilter(model.StatusFilter);

                var cosSummaryReport = await _unitOfWork.FilprideReport.GetCustomerOrderSlipReport(model.DateFrom, model.DateTo, statusFilter, cancellationToken);

                if (cosSummaryReport.Count == 0)
                {
                    TempData["info"] = "No Record Found";
                    return RedirectToAction(nameof(CosSummaryReport));
                }
                // Create the Excel package
                using var package = new ExcelPackage();

                // Add a new worksheet to the Excel package
                var worksheet = package.Workbook.Worksheets.Add("CosSummaryReport");

                // Set the column headers
                var mergedCells = worksheet.Cells["A1:C1"];
                mergedCells.Merge = true;
                mergedCells.Value = "COS SUMMARY REPORT";
                mergedCells.Style.Font.Size = 13;

                worksheet.Cells["A2"].Value = "Date Range:";
                worksheet.Cells["A3"].Value = "Generated By:";
                worksheet.Cells["A4"].Value = "Company:";
                worksheet.Cells["A5"].Value = "Status Filter:";
                worksheet.Cells["A6"].Value = "Date and Time Generated:";

                worksheet.Cells["B2"].Value = $"{dateFrom} - {dateTo}";
                worksheet.Cells["B3"].Value = $"{extractedBy}";
                worksheet.Cells["B4"].Value = _brandingOptions.CompanyName;
                worksheet.Cells["B5"].Value = GetStatusFilterLabel(statusFilter);
                worksheet.Cells["B6"].Value = $"{DateTimeHelper.GetCurrentPhilippineTime()}";

                int row = 7;
                int col = 1;

                worksheet.Cells[row, col].Value = "COS DATE CREATED";col++;
                worksheet.Cells[row, col].Value = "CUSTOMER";col++;
                worksheet.Cells[row, col].Value = "BRANCH";col++;
                worksheet.Cells[row, col].Value = "PRODUCT";col++;
                worksheet.Cells[row, col].Value = "P.O. No.";col++;
                worksheet.Cells[row, col].Value = "COS No.";col++;
                worksheet.Cells[row, col].Value = "PRICE";col++;
                worksheet.Cells[row, col].Value = "VOLUME";col++;
                worksheet.Cells[row, col].Value = "AMOUNT";col++;
                worksheet.Cells[row, col].Value = "FREIGHT";col++;
                worksheet.Cells[row, col].Value = "COS STATUS";col++;
                worksheet.Cells[row, col].Value = "EXP OF COS";col++;
                worksheet.Cells[row, col].Value = "COMMISSIONEE";col++;
                worksheet.Cells[row, col].Value = "COMMISSION RATE";

                // Apply styling to the header row
                using (var range = worksheet.Cells[row, 1, row, col])
                {
                    range.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(153, 102, 255));
                    range.Style.Border.Top.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Left.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Right.Style = ExcelBorderStyle.Thin;
                    range.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                }

                // Populate the data rows
                row++;
                string currencyFormatTwoDecimal = "#,##0.00";
                string currencyFormatFourDecimal = "#,##0.0000";

                foreach (var record in cosSummaryReport)
                {
                    col = 1;
                    worksheet.Cells[row, col].Value = record.Date;
                    worksheet.Cells[row, col].Style.Numberformat.Format = "MMM/dd/yyyy";col++;
                    worksheet.Cells[row, col].Value = record.CustomerName;col++;
                    worksheet.Cells[row, col].Value = record.Branch;col++;
                    worksheet.Cells[row, col].Value = record.ProductName;col++;
                    worksheet.Cells[row, col].Value = record.CustomerPoNo;col++;
                    worksheet.Cells[row, col].Value = record.CustomerOrderSlipNo;col++;
                    worksheet.Cells[row, col].Value = record.DeliveredPrice;
                    worksheet.Cells[row, col].Style.Numberformat.Format = currencyFormatFourDecimal;col++;
                    worksheet.Cells[row, col].Value = record.Quantity;col++;
                    worksheet.Cells[row, col].Value = record.TotalAmount;
                    worksheet.Cells[row, col].Style.Numberformat.Format = currencyFormatTwoDecimal;col++;
                    worksheet.Cells[row, col].Value = record.Freight;
                    worksheet.Cells[row, col].Style.Numberformat.Format = currencyFormatFourDecimal;col++;
                    worksheet.Cells[row, col].Value = record.Status;col++;
                    worksheet.Cells[row, col].Value = record.ExpirationDate;
                    worksheet.Cells[row, col].Style.Numberformat.Format = "MMM/dd/yyyy";col++;
                    worksheet.Cells[row, col].Value = record.CommissioneeName;col++;
                    worksheet.Cells[row, col].Value = record.CommissionRate;
                    worksheet.Cells[row, col].Style.Numberformat.Format = currencyFormatTwoDecimal;

                    row++;
                }

                // Auto-fit columns for better readability
                worksheet.Cells.AutoFitColumns();
                worksheet.View.FreezePanes(8, 1);

                #region -- Audit Trail --

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), "Generate cos summary report excel file", "Accounts Receivable Report");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion

                var fileName = $"COS_Summary_Report_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx";
                var stream = new MemoryStream();
                await package.SaveAsAsync(stream, cancellationToken);
                stream.Position = 0;
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to generate cos summary report excel file. Error: {ErrorMessage}, Stack: {StackTrace}. Generated by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return RedirectToAction(nameof(CosSummaryReport));
            }
        }

        #endregion
    }
}
