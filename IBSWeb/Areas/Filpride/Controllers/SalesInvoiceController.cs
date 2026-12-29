using System.Linq.Dynamic.Core;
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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;

namespace IBSWeb.Areas.Filpride.Controllers
{
    [Area(nameof(Filpride))]
    [Authorize]
    public class SalesInvoiceController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;

        private readonly UserManager<ApplicationUser> _userManager;

        private readonly ApplicationDbContext _dbContext;

        private readonly ILogger<SalesInvoiceController> _logger;

        public SalesInvoiceController(IUnitOfWork unitOfWork, UserManager<ApplicationUser> userManager, ApplicationDbContext dbContext, ILogger<SalesInvoiceController> logger)
        {
            _unitOfWork = unitOfWork;
            _userManager = userManager;
            _dbContext = dbContext;
            _logger = logger;
        }

        private string GetUserFullName()
        {
            return User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value
                   ?? User.Identity?.Name!;
        }

        private static void EnsureDeliveryReceiptMatchesOrderSlip(FilprideDeliveryReceipt deliveryReceipt, FilprideCustomerOrderSlip customerOrderSlip, SalesInvoiceViewModel viewModel)
        {
            if (deliveryReceipt.CustomerOrderSlipId != customerOrderSlip.CustomerOrderSlipId
                || customerOrderSlip.CustomerId != viewModel.CustomerId
                || customerOrderSlip.ProductId != viewModel.ProductId)
            {
                throw new ArgumentException($"Delivery receipt {deliveryReceipt.DeliveryReceiptNo} does not belong to customer order slip {customerOrderSlip.CustomerOrderSlipNo} for the selected customer and product.");
            }
        }

        private static void EnsureDocumentTypesMatch(FilprideDeliveryReceipt deliveryReceipt, string invoiceType)
        {
            if (deliveryReceipt.Type != invoiceType)
            {
                throw new ArgumentException($"Delivery receipt {deliveryReceipt.DeliveryReceiptNo} is {deliveryReceipt.Type}, so it cannot be used for a sales invoice that is {invoiceType}.");
            }
        }

        public IActionResult Index(string? view)
        {
            if (view == nameof(DynamicView.SalesInvoice))
            {
                return View("ExportIndex");
            }

            return View();
        }

        [HttpPost]
        public async Task<IActionResult> GetSalesInvoices([FromForm] DataTablesParameters parameters, DateOnly filterDate, CancellationToken cancellationToken)
        {
            try
            {

                var salesInvoices = _unitOfWork.FilprideSalesInvoice
                    .GetAllQuery(x => true);

                var totalRecords = await salesInvoices.CountAsync(cancellationToken);

                // Search filter
                if (!string.IsNullOrEmpty(parameters.Search.Value))
                {
                    var searchValue = parameters.Search.Value.ToLower();
                    var hasTransactionDate = DateOnly.TryParse(searchValue, out var transactionDate);

                    salesInvoices = salesInvoices
                        .Where(s =>
                            s.SalesInvoiceNo!.ToLower().Contains(searchValue) ||
                            (s.CustomerOrderSlip != null
                                ? s.CustomerOrderSlip.CustomerName
                                : s.Customer!.CustomerName).ToLower().Contains(searchValue) ||
                            s.Terms.ToLower().Contains(searchValue) ||
                            s.Product!.ProductName.ToLower().Contains(searchValue) ||
                            (hasTransactionDate && s.TransactionDate == transactionDate) ||
                            s.Amount.ToString().Contains(searchValue) ||
                            s.CreatedBy!.ToLower().Contains(searchValue) ||
                            s.Status.ToLower().Contains(searchValue) ||
                            s.Remarks.ToLower().Contains(searchValue) ||
                            (s.DeliveryReceipt != null &&
                            s.DeliveryReceipt.DeliveryReceiptNo.ToLower().Contains(searchValue) == true)
                            );
                }
                if (filterDate != DateOnly.MinValue && filterDate != default)
                {
                    salesInvoices = salesInvoices.Where(s => s.TransactionDate == filterDate);
                }

                // Sorting
                if (parameters.Order?.Count > 0)
                {
                    var orderColumn = parameters.Order[0];
                    var columnName = parameters.Columns[orderColumn.Column].Name;
                    var sortDirection = orderColumn.Dir.ToLower() == "asc" ? "ascending" : "descending";

                    salesInvoices = columnName switch
                    {
                        "customerName" => sortDirection == "ascending"
                            ? salesInvoices.OrderBy(si => si.CustomerOrderSlip != null
                                ? si.CustomerOrderSlip.CustomerName
                                : si.Customer!.CustomerName)
                            : salesInvoices.OrderByDescending(si => si.CustomerOrderSlip != null
                                ? si.CustomerOrderSlip.CustomerName
                                : si.Customer!.CustomerName),
                        "productName" => sortDirection == "ascending"
                            ? salesInvoices.OrderBy(si => si.Product!.ProductName)
                            : salesInvoices.OrderByDescending(si => si.Product!.ProductName),
                        _ => salesInvoices.OrderBy($"{columnName} {sortDirection}")
                    };
                }

                var totalFilteredRecords = await salesInvoices.CountAsync(cancellationToken);

                var pagedData = await salesInvoices
                    .Skip(parameters.Start)
                    .Take(parameters.Length)
                    .Select(si => new
                    {
                        si.Amount,
                        si.SalesInvoiceNo,
                        DeliveryReceiptNo = si.DeliveryReceipt != null ? si.DeliveryReceipt.DeliveryReceiptNo : "",
                        si.TransactionDate,
                        CustomerName = si.CustomerOrderSlip != null ? si.CustomerOrderSlip.CustomerName : si.Customer!.CustomerName,
                        si.Terms,
                        si.Product!.ProductName,
                        si.CreatedBy,
                        si.Status,
                        si.SalesInvoiceId,
                        si.PostedBy,
                        si.AmountPaid,
                        si.VoidedBy,
                        si.CanceledBy,
                        si.PaymentStatus,
                    })
                    .ToListAsync(cancellationToken);

                return Json(new
                {
                    draw = parameters.Draw,
                    recordsTotal = totalRecords,
                    recordsFiltered = totalFilteredRecords,
                    data = pagedData
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get sales invoices. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        [Authorize(Policy = nameof(SalesInvoice.SalesInvoiceCreate))]
        [HttpGet]
        public async Task<IActionResult> Create(CancellationToken cancellationToken)
        {

            SalesInvoiceViewModel viewModel = new()
            {
                Customers = await _unitOfWork.GetFilprideCustomerListAsyncById(cancellationToken),
                Products = await _unitOfWork.GetProductListAsyncById(cancellationToken),
                MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.SalesInvoice, cancellationToken)
            };

            return View(viewModel);
        }

        [Authorize(Policy = nameof(SalesInvoice.SalesInvoiceCreate))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(SalesInvoiceViewModel viewModel, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                viewModel.Customers = await _unitOfWork.GetFilprideCustomerListAsyncById(cancellationToken);
                viewModel.Products = await _unitOfWork.GetProductListAsyncById(cancellationToken);
                viewModel.MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.SalesInvoice, cancellationToken);
                TempData["warning"] = "The submitted information is invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
            var customerOrderSlip = await _unitOfWork.FilprideCustomerOrderSlip
                .GetAsync(x => x.CustomerOrderSlipId == viewModel.CustomerOrderSlipId, cancellationToken);

            if (customerOrderSlip == null)
            {
                return NotFound();
            }

            var deliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                .GetAsync(x => x.DeliveryReceiptId == viewModel.DeliveryReceiptId, cancellationToken);

            if (deliveryReceipt == null)
            {
                return NotFound();
            }

            try
            {
                EnsureDeliveryReceiptMatchesOrderSlip(deliveryReceipt, customerOrderSlip, viewModel);
                EnsureDocumentTypesMatch(deliveryReceipt, viewModel.Type);

                var cosTerms = customerOrderSlip.Terms ?? throw new ArgumentException($"Customer order slip {customerOrderSlip.CustomerOrderSlipNo} has no terms.");

                #region Saving Default Entries

                var model = new FilprideSalesInvoice
                {
                    SalesInvoiceNo = await _unitOfWork.FilprideSalesInvoice.GenerateCodeAsync(viewModel.Type, cancellationToken),
                    CustomerId = viewModel.CustomerId,
                    ProductId = viewModel.ProductId,
                    OtherRefNo = deliveryReceipt.ManualDrNo,
                    Quantity = deliveryReceipt.Quantity,
                    UnitPrice = DecimalRoundingHelper.RoundToFour(customerOrderSlip.DeliveredPrice),
                    Amount = DecimalRoundingHelper.ComputeAmountFromUnitPrice(deliveryReceipt.Quantity, customerOrderSlip.DeliveredPrice),
                    Balance = DecimalRoundingHelper.ComputeAmountFromUnitPrice(deliveryReceipt.Quantity, customerOrderSlip.DeliveredPrice),
                    Remarks = viewModel.Remarks,
                    TransactionDate = viewModel.TransactionDate,
                    Discount = viewModel.Discount,
                    DueDate = await _unitOfWork.FilprideSalesInvoice.ComputeDueDateAsync(cosTerms, viewModel.TransactionDate, cancellationToken),
                    PurchaseOrderId = viewModel.PurchaseOrderId,
                    CreatedBy = GetUserFullName(),
                    Type = viewModel.Type,
                    ReceivingReportId = viewModel.ReceivingReportId,
                    CustomerOrderSlipId = viewModel.CustomerOrderSlipId,
                    DeliveryReceiptId = viewModel.DeliveryReceiptId,
                    Terms = cosTerms,
                    CustomerAddress = customerOrderSlip.CustomerAddress,
                    CustomerTin = customerOrderSlip.CustomerTin,
                    CwVatPercent = deliveryReceipt.CwvPercent,
                    CwtPercent = deliveryReceipt.CwtPercent,
                    VatType = deliveryReceipt.CustomerVatType,
                    HasEwt = deliveryReceipt.HasEwt,
                    HasWvat = deliveryReceipt.HasWvat
                };

                if (model.Amount >= model.Discount)
                {
                    #region --Audit Trail Recording

                    FilprideAuditTrail auditTrailBook = new(model.CreatedBy!, $"Create new sales invoice# {model.SalesInvoiceNo}", "Sales Invoice");
                    await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                    #endregion --Audit Trail Recording

                    await _unitOfWork.FilprideSalesInvoice.AddAsync(model, cancellationToken);
                    await _unitOfWork.SaveAsync(cancellationToken);
                    await _unitOfWork.FilprideSalesInvoice.RecalculateTaxBalancesAsync(model.SalesInvoiceId, cancellationToken);
                    await _unitOfWork.SaveAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    TempData["success"] = $"Sales invoice #{model.SalesInvoiceNo} created successfully";
                    return RedirectToAction(nameof(Index));
                }

                viewModel.Customers = await _unitOfWork.GetFilprideCustomerListAsyncById(cancellationToken);
                viewModel.Products = await _unitOfWork.GetProductListAsyncById(cancellationToken);
                TempData["warning"] = "Please input below or exact amount based on the Sales Invoice";
                return View(viewModel);

                #endregion Saving Default Entries
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create sales invoice. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                viewModel.Customers = await _unitOfWork.GetFilprideCustomerListAsyncById(cancellationToken);
                viewModel.Products = await _unitOfWork.GetProductListAsyncById(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [HttpGet]
        public async Task<JsonResult> GetCustomerDetails(int customerId, CancellationToken cancellationToken)
        {
            var customer = await _unitOfWork.FilprideCustomer.GetAsync(c => c.CustomerId == customerId, cancellationToken);
            if (customer == null)
            {
                return Json(null); // Return null if no matching customer is found
            }

            return Json(new
            {
                SoldTo = customer.CustomerName,
                Address = customer.CustomerAddress,
                TinNo = customer.CustomerTin,
                customer.BusinessStyle,
                customer.CustomerType,
                customer.WithHoldingTax,
                CosList = await _unitOfWork.FilprideCustomerOrderSlip.GetCosListPerCustomerAsync(customerId, cancellationToken)
            });
        }

        [HttpGet]
        public async Task<JsonResult> GetProductAndDRDetails(int cosId, string? type, int? salesInvoiceId, CancellationToken cancellationToken)
        {

            var cos = await _unitOfWork.FilprideCustomerOrderSlip.GetAsync(c => c.CustomerOrderSlipId == cosId, cancellationToken);
            if (cos == null)
            {
                return Json(null);
            }

            int? currentDeliveryReceiptId = null;

            if (salesInvoiceId != null)
            {
                var salesInvoice = await _unitOfWork.FilprideSalesInvoice.GetAsync(si => si.SalesInvoiceId == salesInvoiceId, cancellationToken);
                type = salesInvoice?.Type;
                currentDeliveryReceiptId = salesInvoice?.DeliveryReceiptId;
            }

            return Json(new
            {
                cos.Product!.ProductId,
                ProductName = $"{cos.Product.ProductCode} {cos.Product.ProductName}",
                cos.Product.ProductUnit,
                cos.DeliveredPrice,
                cos.Terms,
                cos.CustomerAddress,
                cos.CustomerTin,
                DrList = await _unitOfWork.FilprideDeliveryReceipt.GetDeliveryReceiptListForSalesInvoice(cos.CustomerOrderSlipId, type, currentDeliveryReceiptId, cancellationToken)
            });
        }

        [Authorize(Policy = nameof(SalesInvoice.SalesInvoiceEdit))]
        [HttpGet]
        public async Task<IActionResult> Edit(int id, CancellationToken cancellationToken)
        {
            try
            {

                var existingModel = await _unitOfWork.FilprideSalesInvoice.GetAsync(si => si.SalesInvoiceId == id, cancellationToken);

                if (existingModel == null)
                {
                    return NotFound();
                }

                var minDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.SalesInvoice, cancellationToken);
                if (await _unitOfWork.IsPeriodPostedAsync(Module.SalesInvoice, existingModel.TransactionDate, cancellationToken))
                {
                    throw new ArgumentException($"Cannot edit this record because the period {existingModel.TransactionDate:MMM yyyy} is already closed.");
                }

                var viewModel = new SalesInvoiceViewModel
                {
                    SalesInvoiceId = existingModel.SalesInvoiceId,
                    Customers = await _unitOfWork.GetFilprideCustomerListAsyncById(cancellationToken),
                    Products = await _unitOfWork.GetProductListAsyncById(cancellationToken),
                    SalesInvoiceNo = existingModel.SalesInvoiceNo,
                    BusinessStyle = existingModel.CustomerOrderSlip?.BusinessStyle,
                    CustomerId = existingModel.CustomerId,
                    ProductId = existingModel.ProductId,
                    OtherRefNo = existingModel.OtherRefNo,
                    Quantity = existingModel.Quantity,
                    UnitPrice = existingModel.UnitPrice,
                    Remarks = existingModel.Remarks,
                    TransactionDate = existingModel.TransactionDate,
                    Discount = existingModel.Discount,
                    PurchaseOrderId = existingModel.PurchaseOrderId,
                    Type = existingModel.Type,
                    ReceivingReportId = existingModel.ReceivingReportId,
                    CustomerOrderSlipId = existingModel.CustomerOrderSlipId,
                    DeliveryReceiptId = existingModel.DeliveryReceiptId,
                    Terms = existingModel.Terms,
                    CustomerAddress = existingModel.CustomerAddress,
                    CustomerTin = existingModel.CustomerTin,
                    MinDate = minDate,
                };

                return View(viewModel);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to fetch sales invoice. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                return RedirectToAction(nameof(Index));
            }
        }

        [Authorize(Policy = nameof(SalesInvoice.SalesInvoiceEdit))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(SalesInvoiceViewModel viewModel, CancellationToken cancellationToken)
        {

            if (!ModelState.IsValid)
            {
                viewModel.Customers = await _unitOfWork.GetFilprideCustomerListAsyncById(cancellationToken);
                viewModel.Products = await _unitOfWork.GetProductListAsyncById(cancellationToken);
                viewModel.MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.SalesInvoice, cancellationToken);
                TempData["warning"] = "The submitted information is invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var existingRecord = await _unitOfWork.FilprideSalesInvoice.GetAsync(si => si.SalesInvoiceId == viewModel.SalesInvoiceId, cancellationToken);

                if (existingRecord == null)
                {
                    return NotFound();
                }

                var customerOrderSlip = await _unitOfWork.FilprideCustomerOrderSlip
                    .GetAsync(x => x.CustomerOrderSlipId == viewModel.CustomerOrderSlipId, cancellationToken);

                if (customerOrderSlip == null)
                {
                    return NotFound();
                }

                var deliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                    .GetAsync(x => x.DeliveryReceiptId == viewModel.DeliveryReceiptId, cancellationToken);

                if (deliveryReceipt == null)
                {
                    return NotFound();
                }

                EnsureDeliveryReceiptMatchesOrderSlip(deliveryReceipt, customerOrderSlip, viewModel);

                // These fields are read-only on the form: take them from the linked records, and keep the saved values while the links are unchanged.
                if (existingRecord.DeliveryReceiptId != viewModel.DeliveryReceiptId)
                {
                    EnsureDocumentTypesMatch(deliveryReceipt, existingRecord.Type);
                    existingRecord.OtherRefNo = deliveryReceipt.ManualDrNo;
                    existingRecord.Quantity = deliveryReceipt.Quantity;
                }

                if (existingRecord.CustomerOrderSlipId != viewModel.CustomerOrderSlipId)
                {
                    existingRecord.UnitPrice = DecimalRoundingHelper.RoundToFour(customerOrderSlip.DeliveredPrice);
                    existingRecord.Terms = customerOrderSlip.Terms ?? throw new ArgumentException($"Customer order slip {customerOrderSlip.CustomerOrderSlipNo} has no terms.");
                    existingRecord.CustomerAddress = customerOrderSlip.CustomerAddress;
                    existingRecord.CustomerTin = customerOrderSlip.CustomerTin;
                }

                existingRecord.CustomerId = viewModel.CustomerId;
                existingRecord.TransactionDate = viewModel.TransactionDate;
                existingRecord.PurchaseOrderId = viewModel.PurchaseOrderId;
                existingRecord.Remarks = viewModel.Remarks;
                existingRecord.Discount = viewModel.Discount;
                existingRecord.Amount = DecimalRoundingHelper.ComputeAmountFromUnitPrice(existingRecord.Quantity, existingRecord.UnitPrice);
                existingRecord.Balance = DecimalRoundingHelper.ComputeAmountFromUnitPrice(existingRecord.Quantity, existingRecord.UnitPrice);
                existingRecord.ProductId = viewModel.ProductId;
                existingRecord.ReceivingReportId = viewModel.ReceivingReportId;
                existingRecord.CustomerOrderSlipId = viewModel.CustomerOrderSlipId;
                existingRecord.DeliveryReceiptId = viewModel.DeliveryReceiptId;
                existingRecord.DueDate = await _unitOfWork.FilprideSalesInvoice.ComputeDueDateAsync(existingRecord.Terms, viewModel.TransactionDate, cancellationToken);
                existingRecord.CwVatPercent = deliveryReceipt.CwvPercent;
                existingRecord.CwtPercent = deliveryReceipt.CwtPercent;
                existingRecord.VatType = deliveryReceipt.CustomerVatType;
                existingRecord.HasEwt = deliveryReceipt.HasEwt;
                existingRecord.HasWvat = deliveryReceipt.HasWvat;

                existingRecord.EditedBy = GetUserFullName();
                existingRecord.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(existingRecord.EditedBy!, $"Edited sales invoice# {existingRecord.SalesInvoiceNo}", "Sales Invoice");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _unitOfWork.SaveAsync(cancellationToken);
                await _unitOfWork.FilprideSalesInvoice.RecalculateTaxBalancesAsync(existingRecord.SalesInvoiceId, cancellationToken);
                await _unitOfWork.SaveAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Sales invoice updated successfully";
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit sales invoice. Error: {ErrorMessage}, Stack: {StackTrace}. Edited by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                viewModel.Customers = await _unitOfWork.GetFilprideCustomerListAsyncById(cancellationToken);
                viewModel.Products = await _unitOfWork.GetProductListAsyncById(cancellationToken);
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [Authorize(Policy = nameof(SalesInvoice.SalesInvoicePreview))]
        public async Task<IActionResult> Print(int id, CancellationToken cancellationToken)
        {
            var sales = await _unitOfWork.FilprideSalesInvoice.GetAsync(si => si.SalesInvoiceId == id, cancellationToken);

            if (sales == null)
            {
                return NotFound();
            }

            #region --Audit Trail Recording

            FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Preview sales invoice# {sales.SalesInvoiceNo}", "Sales Invoice");
            await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

            #endregion --Audit Trail Recording

            return View(sales);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(SalesInvoice.SalesInvoicePost))]
        public async Task<IActionResult> Post(int id, CancellationToken cancellationToken)
        {
            var model = await _unitOfWork.FilprideSalesInvoice.GetAsync(s => s.SalesInvoiceId == id, cancellationToken);

            if (model == null)
            {
                return NotFound();
            }

            if (model.PostedBy != null || model.Status == nameof(Status.Posted))
            {
                TempData["info"] = "Sales Invoice has already been posted.";
                return RedirectToAction(nameof(Print), new { id });
            }

            if (await _unitOfWork.IsPeriodPostedAsync(Module.SalesInvoice, model.TransactionDate, cancellationToken))
            {
                TempData["error"] = $"Cannot post this record because the period {model.TransactionDate:MMM yyyy} is already closed.";
                return RedirectToAction(nameof(Print), new { id });
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                model.PostedBy = GetUserFullName();
                model.PostedDate = DateTimeHelper.GetCurrentPhilippineTime();
                model.Status = nameof(Status.Posted);

                #region--DR process

                if (model.DeliveryReceiptId != null)
                {
                    var existingDr = await _unitOfWork.FilprideDeliveryReceipt
                        .GetAsync(dr => dr.DeliveryReceiptId == model.DeliveryReceiptId, cancellationToken)
                                     ?? throw new ArgumentNullException($"The DR#{model.DeliveryReceiptId} not found! Contact MIS Enterprise.");

                    existingDr.HasAlreadyInvoiced = true;
                    existingDr.Status = nameof(DRStatus.Invoiced);
                }

                #endregion

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.PostedBy!, $"Posted sales invoice# {model.SalesInvoiceNo}", "Sales Invoice");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _unitOfWork.SaveAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Sales Invoice has been Posted.";
                return RedirectToAction(nameof(Print), new { id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to post sales invoice. Error: {ErrorMessage}, Stack: {StackTrace}. Posted by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Void(int id, CancellationToken cancellationToken)
        {
            var model = await _unitOfWork.FilprideSalesInvoice.GetAsync(si => si.SalesInvoiceId == id, cancellationToken);

            if (model == null)
            {
                return NotFound();
            }

            var hasAlreadyBeenUsed =
                await _dbContext.FilprideCollectionReceipts.AnyAsync(cr => cr.SalesInvoiceId == model.SalesInvoiceId && cr.Status != nameof(Status.Voided), cancellationToken) ||
                await _dbContext.FilprideDebitMemos.AnyAsync(dm => dm.SalesInvoiceId == model.SalesInvoiceId && dm.Status != nameof(Status.Voided), cancellationToken) ||
                await _dbContext.FilprideCreditMemos.AnyAsync(cm => cm.SalesInvoiceId == model.SalesInvoiceId && cm.Status != nameof(Status.Voided), cancellationToken);

            if (hasAlreadyBeenUsed)
            {
                TempData["info"] = "Please note that this record has already been utilized in collection receipts, debit or credit memo. As a result, voiding it is not permitted.";
                return RedirectToAction(nameof(Index));
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                model.PostedBy = null;
                model.VoidedBy = GetUserFullName();
                model.VoidedDate = DateTimeHelper.GetCurrentPhilippineTime();
                model.Status = nameof(Status.Voided);

                var dr = await _unitOfWork.FilprideDeliveryReceipt
                    .GetAsync(d =>
                        d.HasAlreadyInvoiced &&
                        d.DeliveryReceiptId == model.DeliveryReceiptId,
                        cancellationToken);

                if (dr != null)
                {
                    dr.HasAlreadyInvoiced = false;
                    dr.Status = nameof(DRStatus.ForInvoicing);
                }

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.VoidedBy!, $"Voided sales invoice# {model.SalesInvoiceNo}", "Sales Invoice");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _unitOfWork.SaveAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Json(new { success = true, message = $"Sales Invoice #{model.SalesInvoiceNo} has been voided successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to void sales invoice. Error: {ErrorMessage}, Stack: {StackTrace}. Voided by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                return Json(new { success = false, message = ex.Message });
            }
        }

        [Authorize(Policy = nameof(SalesInvoice.SalesInvoiceCancel))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id, string? cancellationRemarks, CancellationToken cancellationToken)
        {
            var model = await _unitOfWork.FilprideSalesInvoice.GetAsync(si => si.SalesInvoiceId == id, cancellationToken);

            if (model == null)
            {
                return NotFound();
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                model.CanceledBy = GetUserFullName();
                model.CanceledDate = DateTimeHelper.GetCurrentPhilippineTime();
                model.PaymentStatus = nameof(Status.Canceled);
                model.Status = nameof(Status.Canceled);
                model.CancellationRemarks = cancellationRemarks;

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.CanceledBy!, $"Canceled sales invoice# {model.SalesInvoiceNo}", "Sales Invoice");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _unitOfWork.SaveAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Json(new { success = true, message = $"Sales Invoice #{model.SalesInvoiceNo} has been cancelled successfully." });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Failed to cancel sales invoice. Error: {ErrorMessage}, Stack: {StackTrace}. Canceled by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return Json(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> GetPOs(int productId)
        {

            var purchaseOrders = await _unitOfWork.FilpridePurchaseOrder
                .GetAllAsync(po =>
                    po.ProductId == productId && po.QuantityReceived != 0 &&
                    po.PostedBy != null);

            if (purchaseOrders.Any())
            {
                var poList = purchaseOrders.Select(po => new { Id = po.PurchaseOrderId, PONumber = po.PurchaseOrderNo }).ToList();
                return Json(poList);
            }

            return Json(null);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(SalesInvoice.SalesInvoicePreview))]
        public async Task<IActionResult> Printed(int id, CancellationToken cancellationToken)
        {
            var si = await _unitOfWork.FilprideSalesInvoice.GetAsync(x => x.SalesInvoiceId == id, cancellationToken);

            if (si == null)
            {
                return NotFound();
            }

            if (!si.IsPrinted)
            {
                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Printed original copy of sales invoice# {si.SalesInvoiceNo}", "Sales Invoice");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                si.IsPrinted = true;
                await _unitOfWork.SaveAsync(cancellationToken);
            }
            else
            {
                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Printed re-printed copy of sales invoice# {si.SalesInvoiceNo}", "Sales Invoice");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording
            }

            return RedirectToAction(nameof(Print), new { id });
        }

        public async Task<IActionResult> GetDrDetails(int? drId, CancellationToken cancellationToken)
        {
            var dr = await _unitOfWork.FilprideDeliveryReceipt.GetAsync(d => d.DeliveryReceiptId == drId, cancellationToken);

            if (dr == null)
            {
                return Json(null);
            }

            var automatedRr = await _unitOfWork.FilprideReceivingReport.GetAsync(rr => rr.DeliveryReceiptId == dr.DeliveryReceiptId && rr.Status == nameof(Status.Posted), cancellationToken);

            int receivingReportId = 0;

            if (automatedRr != null)
            {
                receivingReportId = automatedRr.ReceivingReportId;
            }

            return Json(new
            {
                TransactionDate = dr.DeliveredDate,
                dr.Quantity,
                receivingReportId,
                dr.PurchaseOrderId,
                OtherRefNo = dr.ManualDrNo,
                Remarks = $"Customer PO# {dr.CustomerOrderSlip!.CustomerPoNo}" +
                          (!dr.Customer!.HasBranch ? "" : $"\nBranch: {dr.CustomerOrderSlip.Branch}")
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GetSalesInvoiceList(
            [FromForm] DataTablesParameters parameters,
            DateTime? dateFrom,
            DateTime? dateTo,
            CancellationToken cancellationToken)
        {
            try
            {

                var salesInvoices = await _unitOfWork.FilprideSalesInvoice
                    .GetAllAsync(si => si.Type == nameof(DocumentType.Documented), cancellationToken);

                // Apply date range filter if provided
                if (dateFrom.HasValue)
                {
                    salesInvoices = salesInvoices
                        .Where(s => s.TransactionDate >= DateOnly.FromDateTime(dateFrom.Value))
                        .ToList();
                }

                if (dateTo.HasValue)
                {
                    salesInvoices = salesInvoices
                        .Where(s => s.TransactionDate <= DateOnly.FromDateTime(dateTo.Value))
                        .ToList();
                }

                // Apply search filter if provided
                if (!string.IsNullOrEmpty(parameters.Search.Value))
                {
                    var searchValue = parameters.Search.Value.ToLower();

                    salesInvoices = salesInvoices
                        .Where(s =>
                            s.SalesInvoiceNo!.ToLower().Contains(searchValue) ||
                            (s.CustomerOrderSlip != null
                                ? s.CustomerOrderSlip.CustomerName
                                : s.Customer!.CustomerName).ToLower().Contains(searchValue) ||
                            s.Terms.ToLower().Contains(searchValue) ||
                            s.TransactionDate.ToString(SD.Date_Format).ToLower().Contains(searchValue) ||
                            s.Amount.ToString().Contains(searchValue) ||
                            s.CreatedBy!.ToLower().Contains(searchValue) ||
                            s.Status.ToLower().Contains(searchValue)
                        )
                        .ToList();
                }

                // Apply sorting if provided
                if (parameters.Order?.Count > 0)
                {
                    var orderColumn = parameters.Order[0];
                    var columnName = parameters.Columns[orderColumn.Column].Name;
                    var sortDirection = orderColumn.Dir.ToLower() == "asc" ? "ascending" : "descending";

                    salesInvoices = columnName == "customerName"
                        ? sortDirection == "ascending"
                            ? salesInvoices.OrderBy(si => si.CustomerOrderSlip != null
                                ? si.CustomerOrderSlip.CustomerName
                                : si.Customer!.CustomerName).ToList()
                            : salesInvoices.OrderByDescending(si => si.CustomerOrderSlip != null
                                ? si.CustomerOrderSlip.CustomerName
                                : si.Customer!.CustomerName).ToList()
                        : salesInvoices
                            .AsQueryable()
                            .OrderBy($"{columnName} {sortDirection}")
                            .ToList();
                }

                var totalRecords = salesInvoices.Count();

                // Apply pagination - HANDLE -1 FOR "ALL"
                IEnumerable<FilprideSalesInvoice> pagedSalesInvoices;

                if (parameters.Length == -1)
                {
                    // "All" selected - return all records
                    pagedSalesInvoices = salesInvoices;
                }
                else
                {
                    // Normal pagination
                    pagedSalesInvoices = salesInvoices
                        .Skip(parameters.Start)
                        .Take(parameters.Length);
                }

                var pagedData = pagedSalesInvoices
                    .Select(x => new
                    {
                        x.SalesInvoiceId,
                        x.SalesInvoiceNo,
                        customerName = x.CustomerOrderSlip != null
                            ? x.CustomerOrderSlip.CustomerName
                            : x.Customer!.CustomerName,
                        x.TransactionDate,
                        x.Terms,
                        x.Amount,
                        x.CreatedBy,
                        x.Status,
                        isPosted = x.PostedBy != null,
                        isVoided = x.VoidedBy != null,
                        isCanceled = x.CanceledBy != null
                    })
                    .ToList();

                return Json(new
                {
                    draw = parameters.Draw,
                    recordsTotal = totalRecords,
                    recordsFiltered = totalRecords,
                    data = pagedData
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get sales invoices. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        //Download as .xlsx file.(Export)
        #region -- export xlsx record --

        [HttpPost]
        public async Task<IActionResult> Export(string selectedRecord)
        {
            if (string.IsNullOrEmpty(selectedRecord))
            {
                // Handle the case where no invoices are selected
                return RedirectToAction(nameof(Index));
            }

            var recordIds = selectedRecord.Split(',').Select(int.Parse).ToList();

            var selectedList = await _unitOfWork.FilprideSalesInvoice
                .GetAllAsync(invoice => recordIds.Contains(invoice.SalesInvoiceId));

            // Create the Excel package
            using var package = new ExcelPackage();
            // Add a new worksheet to the Excel package
            var worksheet = package.Workbook.Worksheets.Add("SalesInvoice");

            worksheet.Cells["A1"].Value = "OtherRefNo";
            worksheet.Cells["B1"].Value = "Quantity";
            worksheet.Cells["C1"].Value = "UnitPrice";
            worksheet.Cells["D1"].Value = "Amount";
            worksheet.Cells["E1"].Value = "Net of Vat";
            worksheet.Cells["F1"].Value = "Vat";
            worksheet.Cells["G1"].Value = "CWT";
            worksheet.Cells["H1"].Value = "Remarks";
            worksheet.Cells["I1"].Value = "Status";
            worksheet.Cells["J1"].Value = "TransactionDate";
            worksheet.Cells["K1"].Value = "Discount";
            worksheet.Cells["L1"].Value = "AmountPaid";
            worksheet.Cells["M1"].Value = "Balance";
            worksheet.Cells["N1"].Value = "IsPaid";
            worksheet.Cells["O1"].Value = "CwtBalance";
            worksheet.Cells["P1"].Value = "CwVatBalance";
            worksheet.Cells["Q1"].Value = "CwtAmountPaid";
            worksheet.Cells["R1"].Value = "CwVatAmountPaid";
            worksheet.Cells["S1"].Value = "DueDate";
            worksheet.Cells["T1"].Value = "CreatedBy";
            worksheet.Cells["U1"].Value = "CreatedDate";
            worksheet.Cells["V1"].Value = "CancellationRemarks";
            worksheet.Cells["W1"].Value = "OriginalReceivingReportId";
            worksheet.Cells["X1"].Value = "OriginalCustomerId";
            worksheet.Cells["Y1"].Value = "OriginalPOId";
            worksheet.Cells["Z1"].Value = "OriginalProductId";
            worksheet.Cells["AA1"].Value = "OriginalSeriesNumber";
            worksheet.Cells["AB1"].Value = "OriginalDocumentId";
            worksheet.Cells["AC1"].Value = "PostedBy";
            worksheet.Cells["AD1"].Value = "PostedDate";
            worksheet.Cells["AE1"].Value = "EditedBy";
            worksheet.Cells["AF1"].Value = "EditedDate";
            worksheet.Cells["AG1"].Value = "CanceledBy";
            worksheet.Cells["AH1"].Value = "CanceledDate";
            worksheet.Cells["AI1"].Value = "VoidedBy";
            worksheet.Cells["AJ1"].Value = "VoidedDate";
            worksheet.Cells["AK1"].Value = "Customer Type";
            worksheet.Cells["AL1"].Value = "Customer Name";
            worksheet.Cells["AM1"].Value = "CustomerAddress";
            worksheet.Cells["AN1"].Value = "CustomerTin";
            worksheet.Cells["AO1"].Value = "PaymentStatus";
            worksheet.Cells["AP1"].Value = "PurchaseOrderId";
            worksheet.Cells["AQ1"].Value = "ReceivingReportId";
            worksheet.Cells["AR1"].Value = "DeliveryReceiptId";
            worksheet.Cells["AS1"].Value = "CustomerOrderSlipId";
            worksheet.Cells["AT1"].Value = "Terms";
            worksheet.Cells["AU1"].Value = "DebitAmount";
            worksheet.Cells["AV1"].Value = "CreditAmount";
            worksheet.Cells["AW1"].Value = "CwtPercent";
            worksheet.Cells["AX1"].Value = "CwVatPercent";

            int row = 2;

            foreach (var item in selectedList)
            {
                var vatableAmount = item.VatType == SD.VatType_Vatable ? item.Amount / 1.12m : item.Amount;
                var vatAmount = item.VatType == SD.VatType_Vatable ? item.Amount - vatableAmount : 0m;

                worksheet.Cells[row, 1].Value = item.OtherRefNo;
                worksheet.Cells[row, 2].Value = item.Quantity;
                worksheet.Cells[row, 3].Value = item.UnitPrice;
                worksheet.Cells[row, 4].Value = item.Amount;
                worksheet.Cells[row, 5].Value = vatableAmount;
                worksheet.Cells[row, 6].Value = vatAmount;
                worksheet.Cells[row, 7].Value = item.CwtAmountPaid + item.CwtBalance;
                worksheet.Cells[row, 8].Value = item.Remarks;
                worksheet.Cells[row, 9].Value = item.Status;
                worksheet.Cells[row, 10].Value = item.TransactionDate.ToString("yyyy-MM-dd");
                worksheet.Cells[row, 11].Value = item.Discount;
                worksheet.Cells[row, 12].Value = item.AmountPaid;
                worksheet.Cells[row, 13].Value = item.Balance;
                worksheet.Cells[row, 14].Value = item.IsPaid;
                worksheet.Cells[row, 15].Value = item.CwtBalance;
                worksheet.Cells[row, 16].Value = item.CwVatBalance;
                worksheet.Cells[row, 17].Value = item.CwtAmountPaid;
                worksheet.Cells[row, 18].Value = item.CwVatAmountPaid;
                worksheet.Cells[row, 19].Value = item.DueDate.ToString("yyyy-MM-dd");
                worksheet.Cells[row, 20].Value = item.CreatedBy;
                worksheet.Cells[row, 21].Value = item.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                worksheet.Cells[row, 22].Value = item.CancellationRemarks;
                worksheet.Cells[row, 23].Value = item.ReceivingReportId;
                worksheet.Cells[row, 24].Value = item.CustomerId;
                worksheet.Cells[row, 25].Value = item.PurchaseOrderId;
                worksheet.Cells[row, 26].Value = item.ProductId;
                worksheet.Cells[row, 27].Value = item.SalesInvoiceNo;
                worksheet.Cells[row, 28].Value = item.SalesInvoiceId;
                worksheet.Cells[row, 29].Value = item.PostedBy;
                worksheet.Cells[row, 30].Value = item.PostedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                worksheet.Cells[row, 31].Value = item.EditedBy;
                worksheet.Cells[row, 32].Value = item.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                worksheet.Cells[row, 33].Value = item.CanceledBy;
                worksheet.Cells[row, 34].Value = item.CanceledDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                worksheet.Cells[row, 35].Value = item.VoidedBy;
                worksheet.Cells[row, 36].Value = item.VoidedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                worksheet.Cells[row, 37].Value = item.Customer?.CustomerType;
                worksheet.Cells[row, 38].Value = item.CustomerOrderSlip != null ? item.CustomerOrderSlip.CustomerName : item.Customer?.CustomerName;
                worksheet.Cells[row, 39].Value = item.CustomerAddress;
                worksheet.Cells[row, 40].Value = item.CustomerTin;
                worksheet.Cells[row, 41].Value = item.PaymentStatus;
                worksheet.Cells[row, 42].Value = item.PurchaseOrderId;
                worksheet.Cells[row, 43].Value = item.ReceivingReportId;
                worksheet.Cells[row, 44].Value = item.DeliveryReceiptId;
                worksheet.Cells[row, 45].Value = item.CustomerOrderSlipId;
                worksheet.Cells[row, 46].Value = item.Terms;
                worksheet.Cells[row, 47].Value = item.DebitAmount;
                worksheet.Cells[row, 48].Value = item.CreditAmount;
                worksheet.Cells[row, 49].Value = item.CwtPercent;
                worksheet.Cells[row, 50].Value = item.CwVatPercent;

                row++;
            }

            // Convert the Excel package to a byte array
            var excelBytes = await package.GetAsByteArrayAsync();

            return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"SalesInvoiceList_IBS_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
        }

        #endregion -- export xlsx record --

        [HttpGet]
        public IActionResult GetAllSalesInvoiceIds()
        {
            var invoiceIds = _unitOfWork.FilprideSalesInvoice
                .GetAllAsync(invoice => invoice.Type == nameof(DocumentType.Documented))
                .Result
                .Select(invoice => invoice.SalesInvoiceId);

            return Json(invoiceIds);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(SalesInvoice.SalesInvoiceUnpost))]
        public async Task<IActionResult> Unpost(int id, CancellationToken cancellationToken)
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var salesInvoice = await _dbContext.FilprideSalesInvoices
                                                          .FirstOrDefaultAsync(x => x.SalesInvoiceId == id, cancellationToken)
                                                      ?? throw new NullReferenceException("Sales invoice id not found.");

                if (await _unitOfWork.IsPeriodPostedAsync(Module.SalesInvoice, salesInvoice.TransactionDate, cancellationToken))
                {
                    TempData["error"] = $"Cannot unpost this record because the period {salesInvoice.TransactionDate:MMM yyyy} is already closed.";
                    return RedirectToAction(nameof(Print), new { id });
                }

                salesInvoice.PostedBy = null;
                salesInvoice.PostedDate = null;
                salesInvoice.Status = nameof(Status.Pending);

                if (salesInvoice.DeliveryReceiptId != null)
                {
                    var existingDr = await _unitOfWork.FilprideDeliveryReceipt
                                         .GetAsync(dr => dr.DeliveryReceiptId == salesInvoice.DeliveryReceiptId, cancellationToken)
                                     ?? throw new ArgumentNullException($"The DR#{salesInvoice.DeliveryReceiptId} not found! Contact MIS Enterprise.");

                    existingDr.HasAlreadyInvoiced = false;
                    existingDr.Status = nameof(DRStatus.ForInvoicing);
                }

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Unposted sales invoice# {salesInvoice.SalesInvoiceNo}", "Sales Invoice");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Sales invoice has been Unposted.";

                return RedirectToAction(nameof(Print), new { id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to unpost sales invoice. Error: {ErrorMessage}, Stack: {StackTrace}. Unposted by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }
    }
}
