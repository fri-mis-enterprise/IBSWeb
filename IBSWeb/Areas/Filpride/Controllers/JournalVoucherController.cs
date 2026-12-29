using System.Linq.Dynamic.Core;
using System.Security.Claims;
using IBS.DTOs;
using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models.Enums;
using IBS.Models.Filpride.AccountsPayable;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.MasterFile;
using IBS.Models.Filpride.ViewModels;
using IBS.Models.Filpride;
using IBS.Models;
using IBS.Services;
using IBS.Utility.Constants;
using IBS.Utility.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;

namespace IBSWeb.Areas.Filpride.Controllers
{
    [Area(nameof(Filpride))]
    [Authorize]
    public class JournalVoucherController : Controller
    {
        private readonly ApplicationDbContext _dbContext;

        private readonly UserManager<ApplicationUser> _userManager;

        private readonly IUnitOfWork _unitOfWork;

        private readonly ILogger<JournalVoucherController> _logger;

        private const string FilterTypeClaimType = "JournalVoucher.FilterType";

        private readonly ISubAccountResolver _subAccountResolver;

        public JournalVoucherController(ApplicationDbContext dbContext,
            UserManager<ApplicationUser> userManager,
            IUnitOfWork unitOfWork,
            ILogger<JournalVoucherController> logger,
            ISubAccountResolver subAccountResolver)
        {
            _dbContext = dbContext;
            _userManager = userManager;
            _unitOfWork = unitOfWork;
            _logger = logger;
            _subAccountResolver = subAccountResolver;
        }

        private string GetUserFullName()
        {
            return User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value
                   ?? User.Identity?.Name!;
        }

        private async Task UpdateFilterTypeClaim(string filterType)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user != null)
            {
                var existingClaim = (await _userManager.GetClaimsAsync(user))
                    .FirstOrDefault(c => c.Type == FilterTypeClaimType);

                if (existingClaim != null)
                {
                    await _userManager.RemoveClaimAsync(user, existingClaim);
                }

                if (!string.IsNullOrEmpty(filterType))
                {
                    await _userManager.AddClaimAsync(user, new Claim(FilterTypeClaimType, filterType));
                }
            }
        }

        private async Task<string?> GetCurrentFilterType()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return null;
            }

            var claims = await _userManager.GetClaimsAsync(user);
            return claims.FirstOrDefault(c => c.Type == FilterTypeClaimType)?.Value;
        }

        private async Task<List<SelectListItem>> GetAccruedAccountsAsync(CancellationToken cancellationToken)
        {
            return await _dbContext.FilprideChartOfAccounts
                .Where(coa => coa.AccountName.Contains("Accrued") && !coa.HasChildren)
                .OrderBy(x => x.AccountNumber)
                .Select(coa => new SelectListItem
                {
                    Value = coa.AccountNumber,
                    Text = $"{coa.AccountNumber} - {coa.AccountName}"
                })
                .ToListAsync(cancellationToken);
        }

        private async Task<string?> GetSupplierEmployeeNumberAsync(int supplierId, CancellationToken cancellationToken)
        {
            return await _dbContext.FilprideSuppliers
                .Where(s => s.SupplierId == supplierId && s.Category == "Employee")
                .Select(s => s.EmployeeNumber)
                .FirstOrDefaultAsync(cancellationToken);
        }

        private async Task<List<SelectListItem>> GetLiquidationCheckVoucherHeadersAsync(int supplierId, int? selectedCvId, CancellationToken cancellationToken)
        {
            return await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    c.IsAdvances &&
                    c.IsEmployeeAdvance &&
                    c.SupplierId == supplierId &&
                    (c.Status == nameof(CheckVoucherPaymentStatus.Unliquidated) || c.CheckVoucherHeaderId == selectedCvId))
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);
        }

        private async Task<List<SelectListItem>> GetLiquidationProvisionalReceiptsAsync(int supplierId, string? selectedPrNo, CancellationToken cancellationToken)
        {
            var employeeNumber = await GetSupplierEmployeeNumberAsync(supplierId, cancellationToken);

            if (string.IsNullOrWhiteSpace(employeeNumber))
            {
                return [];
            }

            return await _dbContext.FilprideProvisionalReceipts
                .OrderByDescending(pr => pr.TransactionDate)
                .ThenByDescending(pr => pr.SeriesNumber)
                .Where(pr =>

                    pr.TaggedSupplier != null &&
                    pr.TaggedSupplier.EmployeeNumber == employeeNumber &&
                    ((pr.Status != nameof(CollectionReceiptStatus.Canceled) &&
                      pr.Status != nameof(CollectionReceiptStatus.Voided)) ||
                     pr.SeriesNumber == selectedPrNo))
                .Select(pr => new SelectListItem
                {
                    Value = pr.SeriesNumber,
                    Text = pr.SeriesNumber
                })
                .ToListAsync(cancellationToken);
        }

        private async Task PopulateLiquidationDependenciesAsync(JournalVoucherViewModel viewModel, CancellationToken cancellationToken, int? selectedCvId = null, string? selectedPrNo = null)
        {
            viewModel.COA = await _unitOfWork.GetChartOfAccountListAsyncByNo(cancellationToken);
            viewModel.Suppliers = await _unitOfWork.GetFilprideEmployeeSupplierListAsyncById(cancellationToken);
            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            if (viewModel.SupplierId.HasValue)
            {
                viewModel.CheckVoucherHeaders = await GetLiquidationCheckVoucherHeadersAsync(viewModel.SupplierId.Value, selectedCvId ?? viewModel.CVId, cancellationToken);
                viewModel.ProvisionalReceipts = await GetLiquidationProvisionalReceiptsAsync(viewModel.SupplierId.Value, selectedPrNo ?? viewModel.PRNo, cancellationToken);
                return;
            }

            viewModel.CheckVoucherHeaders = new List<SelectListItem>();
            viewModel.ProvisionalReceipts = new List<SelectListItem>();
        }

        public async Task<IActionResult> Index(string? view, string filterType)
        {
            await UpdateFilterTypeClaim(filterType);
            ViewBag.FilterType = await GetCurrentFilterType();

            if (view == nameof(DynamicView.JournalVoucher))
            {
                return View("ExportIndex");
            }

            return View();
        }

        [HttpPost]
        public async Task<IActionResult> GetJournalVouchers([FromForm] DataTablesParameters parameters, DateOnly filterDate, CancellationToken cancellationToken)
        {
            try
            {

                var filterTypeClaim = await GetCurrentFilterType();

                var journalVoucherHeader = _unitOfWork.FilprideJournalVoucher
                    .GetAllQuery(x => true);

                var totalRecords = await journalVoucherHeader.CountAsync(cancellationToken);

                // Apply status filter based on filterType
                if (!string.IsNullOrEmpty(filterTypeClaim))
                {
                    switch (filterTypeClaim)
                    {
                        case "ForApprovalOfOA":
                            journalVoucherHeader = journalVoucherHeader.Where(jv =>
                                jv.Status == nameof(JvStatus.ForApproval) &&
                                jv.JvType == nameof(JvType.Liquidation));
                            break;
                        case "ForApprovalOfMA":
                            journalVoucherHeader = journalVoucherHeader.Where(jv =>
                                jv.Status == nameof(JvStatus.ForApproval) &&
                                jv.JvType != nameof(JvType.Liquidation));
                            break;
                    }
                }

                // Search filter
                if (!string.IsNullOrEmpty(parameters.Search.Value))
                {
                    var searchValue = parameters.Search.Value.ToLower();
                    var hasDate = DateOnly.TryParse(searchValue, out var date);

                    journalVoucherHeader = journalVoucherHeader
                    .Where(s =>
                        s.JournalVoucherHeaderNo!.ToLower().Contains(searchValue) ||
                        (hasDate && s.Date == date) ||
                        s.References!.ToLower().Contains(searchValue) == true ||
                        s.CheckVoucherHeader!.CheckVoucherHeaderNo!.ToLower().Contains(searchValue) == true ||
                        s.Particulars.ToLower().Contains(searchValue) ||
                        (s.CRNo != null && s.CRNo.ToLower().Contains(searchValue)) ||
                        s.JVReason.ToLower().Contains(searchValue) ||
                        s.CreatedBy!.ToLower().Contains(searchValue)
                        );
                }
                if (filterDate != DateOnly.MinValue && filterDate != default)
                {
                    journalVoucherHeader = journalVoucherHeader.Where(s => s.Date == filterDate);
                }

                // Sorting
                if (parameters.Order?.Count > 0)
                {
                    var orderColumn = parameters.Order[0];
                    var columnName = parameters.Columns[orderColumn.Column].Data;
                    var sortDirection = orderColumn.Dir.ToLower() == "asc" ? "ascending" : "descending";

                    journalVoucherHeader = journalVoucherHeader
                        .OrderBy($"{columnName} {sortDirection}");
                }

                var totalFilteredRecords = await journalVoucherHeader.CountAsync(cancellationToken);

                var pagedData = await journalVoucherHeader
                    .Skip(parameters.Start)
                    .Take(parameters.Length)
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
                _logger.LogError(ex, "Failed to get journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCreateLiquidation))]
        [HttpGet]
        public async Task<IActionResult> CreateLiquidation(CancellationToken cancellationToken)
        {
            var viewModel = new JournalVoucherViewModel();

            await PopulateLiquidationDependenciesAsync(viewModel, cancellationToken);

            return View(viewModel);
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCreateLiquidation))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateLiquidation(JournalVoucherViewModel viewModel, CancellationToken cancellationToken)
        {

            await PopulateLiquidationDependenciesAsync(viewModel, cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information you submitted is not valid!";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                #region --Saving the default entries

                var generateJvNo = await _unitOfWork.FilprideJournalVoucher.GenerateCodeAsync(viewModel.Type, cancellationToken);
                var getCheckVoucherHeader = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(x => x.CheckVoucherHeaderId == viewModel.CVId, cancellationToken: cancellationToken);
                //JV Header Entry
                var model = new FilprideJournalVoucherHeader
                {
                    Type = viewModel.Type,
                    JournalVoucherHeaderNo = generateJvNo,
                    Date = viewModel.TransactionDate,
                    References = viewModel.References,
                    CVId = viewModel.CVId,
                    Particulars = viewModel.Particulars,
                    CRNo = viewModel.PRNo,
                    JVReason = viewModel.JVReason,
                    CreatedBy = GetUserFullName(),
                    JvType = nameof(JvType.Liquidation),
                    Payee = getCheckVoucherHeader!.Payee
                };

                await _dbContext.AddAsync(model, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                #endregion --Saving the default entries

                #region Details

                var cv = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(x => x.CheckVoucherHeaderId == model.CVId, cancellationToken)
                         ?? throw new NullReferenceException($"CV id {model.CVId} not found");

                var jvDetails = new List<FilprideJournalVoucherDetail>();

                foreach (var detail in viewModel.Details!)
                {
                    var currentAccountNumber = detail.AccountNumber;
                    var accountTitle = await _unitOfWork.FilprideChartOfAccount
                                           .GetAsync(coa => coa.AccountNumber == currentAccountNumber, cancellationToken)
                                       ?? throw new NullReferenceException($"Account number {currentAccountNumber} not found");

                    var isAdvances = accountTitle.AccountName.Contains("Advances to Employees");

                    jvDetails.Add(
                        new FilprideJournalVoucherDetail
                        {
                            AccountNo = currentAccountNumber,
                            AccountName = accountTitle.AccountName,
                            TransactionNo = generateJvNo,
                            JournalVoucherHeaderId = model.JournalVoucherHeaderId,
                            Debit = detail.Debit,
                            Credit = detail.Credit,
                            SubAccountType = isAdvances ? SubAccountType.Supplier : detail.SubAccountId != null ? SubAccountType.Supplier : null,
                            SubAccountId = isAdvances ? cv.SupplierId : detail.SubAccountId,
                            SubAccountName = isAdvances ? cv.Payee : detail.SubAccountCodeName,
                        }
                    );
                }

                #endregion Details

                await _dbContext.AddRangeAsync(jvDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.CreatedBy, $"Created new journal voucher# {model.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await _unitOfWork.Notifications.NotifyApproversAsync("AccountingManager", $"Journal voucher# {model.JournalVoucherHeaderNo}", cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = $"Journal voucher # {model.JournalVoucherHeaderNo} created successfully";

                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        public async Task<IActionResult> GetCV(int id, CancellationToken cancellationToken)
        {
            var model = await _dbContext.FilprideCheckVoucherHeaders
                .Include(s => s.Supplier)
                .Include(cvd => cvd.Details)
                .FirstOrDefaultAsync(cvh => cvh.CheckVoucherHeaderId == id, cancellationToken);

            if (model != null)
            {
                var chartOfAccount = _unitOfWork.FilprideChartOfAccount
                    .GetAllQuery(x =>
                        (x.AccountNumber.StartsWith("55") ||
                         x.AccountNumber.StartsWith("65")) &&
                                      !x.HasChildren)
                    .Select(x => new
                    {
                        x.AccountNumber,
                        x.AccountName
                    })
                    .OrderBy(x => x.AccountNumber)
                    .ToList();
                var details = model.Details!
                    .Select(x => new
                    {
                        x.AccountNo,
                        x.AccountName,
                        x.Debit,
                        x.Credit
                    })
                    .ToList();

                return Json(new
                {
                    CVNo = model.CheckVoucherHeaderNo,
                    model.Date,
                    Name = model.SupplierName,
                    Address = model.Address,
                    TinNo = model.Tin,
                    model.PONo,
                    model.SINo,
                    model.Payee,
                    Amount = model.Total,
                    model.Particulars,
                    model.CheckNo,
                    Details = details,
                    TotalDebit = model.Details!.Sum(cvd => cvd.Debit),
                    TotalCredit = model.Details!.Sum(cvd => cvd.Credit),
                    ChartOfAccount = chartOfAccount
                });
            }

            return Json(null);
        }

        [HttpGet]
        public async Task<IActionResult> GetLiquidationCheckVouchersByEmployee(int supplierId, int? selectedCvId, CancellationToken cancellationToken = default)
        {

            var selectList = await GetLiquidationCheckVoucherHeadersAsync(supplierId, selectedCvId, cancellationToken);
            return Json(selectList);
        }

        [HttpGet]
        public async Task<IActionResult> GetProvisionalReceiptsByEmployee(int supplierId, string? selectedPrNo, CancellationToken cancellationToken = default)
        {

            var selectList = await GetLiquidationProvisionalReceiptsAsync(supplierId, selectedPrNo, cancellationToken);
            return Json(selectList);
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherPreview))]
        [HttpGet]
        public async Task<IActionResult> Print(int? id, CancellationToken cancellationToken)
        {
            if (id == null)
            {
                return NotFound();
            }

            var header = await _dbContext.FilprideJournalVoucherHeaders
                .Include(cv => cv.CheckVoucherHeader)
                .ThenInclude(supplier => supplier!.Supplier)
                .Include(jv => jv.Details)
                .FirstOrDefaultAsync(jvh => jvh.JournalVoucherHeaderId == id.Value, cancellationToken);

            if (header == null)
            {
                return NotFound();
            }

            var viewModel = new JournalVoucherVM
            {
                Header = header,
                Details = header.Details!.ToList(),
            };

            viewModel.IsAmortization = await _dbContext
                .JvAmortizationSettings
                .AnyAsync(jv => jv.JvId == id.Value && jv.IsActive, cancellationToken);

            #region --Audit Trail Recording

            FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Preview journal voucher# {header.JournalVoucherHeaderNo}", "Journal Voucher");
            await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

            #endregion --Audit Trail Recording

            ViewBag.FilterType = await GetCurrentFilterType();
            return View(viewModel);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherPost))]
        public async Task<IActionResult> Post(int id, CancellationToken cancellationToken)
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var modelHeader = await _dbContext.FilprideJournalVoucherHeaders
                    .FirstOrDefaultAsync(x => x.JournalVoucherHeaderId == id, cancellationToken);

                if (modelHeader == null)
                {
                    return NotFound();
                }

                if (modelHeader.PostedBy != null)
                {
                    TempData["info"] = "Journal Voucher has already been posted.";
                    return RedirectToAction(nameof(Print), new { id });
                }

                if (await _unitOfWork.IsPeriodPostedAsync(Module.JournalVoucher, modelHeader.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot post this record because the period {modelHeader.Date:MMM yyyy} is already closed.");
                }

                var modelDetails = await _dbContext.FilprideJournalVoucherDetails
                    .Where(jvd => jvd.JournalVoucherHeaderId == modelHeader.JournalVoucherHeaderId)
                    .ToListAsync(cancellationToken: cancellationToken);

                modelHeader.PostedBy = GetUserFullName();
                modelHeader.PostedDate = DateTimeHelper.GetCurrentPhilippineTime();
                modelHeader.Status = nameof(Status.Posted);

                await _unitOfWork.FilprideJournalVoucher.PostAsync(modelHeader, modelDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(modelHeader.PostedBy!, $"Posted journal voucher# {modelHeader.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Journal Voucher has been Posted.";
                return RedirectToAction(nameof(Print), new { id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to post journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Posted by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Void(int id, CancellationToken cancellationToken)
        {
            var model = await _dbContext.FilprideJournalVoucherHeaders
                .FirstOrDefaultAsync(x => x.JournalVoucherHeaderId == id, cancellationToken);

            if (model == null)
            {
                return NotFound();
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                model.PostedBy = null;
                model.VoidedBy = GetUserFullName();
                model.VoidedDate = DateTimeHelper.GetCurrentPhilippineTime();
                model.Status = nameof(JvStatus.Voided);

                await _unitOfWork.GeneralLedger.ReverseEntries(model.JournalVoucherHeaderNo, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.VoidedBy!, $"Voided journal voucher# {model.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Json(new { success = true, message = $"Journal Voucher #{model.JournalVoucherHeaderNo} has been voided successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to void journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                return Json(new { success = false, message = ex.Message });
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCancel))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id, string? cancellationRemarks, CancellationToken cancellationToken)
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var model = await _dbContext.FilprideJournalVoucherHeaders
                    .FirstOrDefaultAsync(x => x.JournalVoucherHeaderId == id, cancellationToken);

                if (model == null)
                {
                    return NotFound();
                }

                if (await _unitOfWork.IsPeriodPostedAsync(Module.JournalVoucher, model.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot cancel this record because the period {model.Date:MMM yyyy} is already closed.");
                }

                model.CanceledBy = GetUserFullName();
                model.CanceledDate = DateTimeHelper.GetCurrentPhilippineTime();
                model.Status = nameof(JvStatus.Canceled);
                model.CancellationRemarks = cancellationRemarks;

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.CanceledBy!, $"Canceled journal voucher# {model.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Json(new { success = true, message = $"Journal Voucher #{model.JournalVoucherHeaderNo} has been cancelled successfully." });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Failed to cancel journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Canceled by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return Json(new { success = false, message = ex.Message });
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherEditLiquidation))]
        [HttpGet]
        public async Task<IActionResult> EditLiquidation(int id, CancellationToken cancellationToken)
        {

            try
            {
                var existingHeaderModel = await _dbContext.FilprideJournalVoucherHeaders
                    .Include(jv => jv.CheckVoucherHeader)
                    .FirstOrDefaultAsync(cvh => cvh.JournalVoucherHeaderId == id, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                var minDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

                if (await _unitOfWork.IsPeriodPostedAsync(Module.JournalVoucher, existingHeaderModel.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot edit this record because the period {existingHeaderModel.Date:MMM yyyy} is already closed.");
                }

                var existingDetailsModel = await _dbContext.FilprideJournalVoucherDetails
                    .Where(cvd => cvd.JournalVoucherHeaderId == existingHeaderModel.JournalVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                JournalVoucherViewModel model = new()
                {
                    JVId = existingHeaderModel.JournalVoucherHeaderId,
                    JVNo = existingHeaderModel.JournalVoucherHeaderNo,
                    TransactionDate = existingHeaderModel.Date,
                    References = existingHeaderModel.References,
                    CVId = existingHeaderModel.CVId,
                    SupplierId = existingHeaderModel.CheckVoucherHeader?.SupplierId,
                    Particulars = existingHeaderModel.Particulars,
                    PRNo = existingHeaderModel.CRNo,
                    JVReason = existingHeaderModel.JVReason,
                    Details = existingDetailsModel.Select(d => new JournalVoucherDetailViewModel
                    {
                        AccountNumber = d.AccountNo,
                        AccountTitle = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit,
                        SubAccountId = d.SubAccountId,
                        SubAccountCodeName = d.SubAccountName
                    }).ToList(),
                    MinDate = minDate
                };

                await PopulateLiquidationDependenciesAsync(model, cancellationToken, existingHeaderModel.CVId, existingHeaderModel.CRNo);

                return View(model);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to fetch jv. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherEditLiquidation))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditLiquidation(JournalVoucherViewModel viewModel, CancellationToken cancellationToken)
        {

            await PopulateLiquidationDependenciesAsync(viewModel, cancellationToken, viewModel.CVId, viewModel.PRNo);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var existingHeaderModel = await _unitOfWork.FilprideJournalVoucher
                    .GetAsync(x => x.JournalVoucherHeaderId == viewModel.JVId, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                await _dbContext.FilprideJournalVoucherDetails
                    .Where(d => d.JournalVoucherHeaderId == existingHeaderModel.JournalVoucherHeaderId)
                    .ExecuteDeleteAsync(cancellationToken);

                await _dbContext.SaveChangesAsync(cancellationToken);

                var getCheckVoucherHeader = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(x => x.CheckVoucherHeaderId == viewModel.CVId, cancellationToken: cancellationToken);

                #region --Saving the default entries

                existingHeaderModel.JournalVoucherHeaderNo = viewModel.JVNo;
                existingHeaderModel.Date = viewModel.TransactionDate;
                existingHeaderModel.References = viewModel.References;
                existingHeaderModel.CVId = viewModel.CVId;
                existingHeaderModel.Particulars = viewModel.Particulars;
                existingHeaderModel.CRNo = viewModel.PRNo;
                existingHeaderModel.JVReason = viewModel.JVReason;
                existingHeaderModel.EditedBy = GetUserFullName();
                existingHeaderModel.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();
                existingHeaderModel.Payee = getCheckVoucherHeader!.Payee;

                #endregion --Saving the default entries

                #region Details

                var cv = await _unitOfWork.FilprideCheckVoucher
                             .GetAsync(x => x.CheckVoucherHeaderId == existingHeaderModel.CVId, cancellationToken)
                         ?? throw new NullReferenceException($"CV id {existingHeaderModel.CVId} not found");

                var jvDetails = new List<FilprideJournalVoucherDetail>();

                foreach (var detail in viewModel.Details!)
                {
                    var currentAccountNumber = detail.AccountNumber;
                    var accountTitle = await _unitOfWork.FilprideChartOfAccount
                                           .GetAsync(coa => coa.AccountNumber == currentAccountNumber, cancellationToken)
                                       ?? throw new NullReferenceException($"Account number {currentAccountNumber} not found");

                    var isAdvances = accountTitle.AccountName.Contains("Advances to Employees");

                    jvDetails.Add(
                        new FilprideJournalVoucherDetail
                        {
                            AccountNo = currentAccountNumber,
                            AccountName = accountTitle.AccountName,
                            TransactionNo = existingHeaderModel.JournalVoucherHeaderNo!,
                            JournalVoucherHeaderId = existingHeaderModel.JournalVoucherHeaderId,
                            Debit = detail.Debit,
                            Credit = detail.Credit,
                            SubAccountType = isAdvances ? SubAccountType.Supplier : detail.SubAccountId != null ? SubAccountType.Supplier : null,
                            SubAccountId = isAdvances ? cv.SupplierId : detail.SubAccountId,
                            SubAccountName = isAdvances ? cv.Payee : detail.SubAccountCodeName,
                        }
                    );
                }

                #endregion Details

                await _dbContext.AddRangeAsync(jvDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(existingHeaderModel.EditedBy!, $"Edited journal voucher# {existingHeaderModel.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);  // await the SaveChangesAsync method
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Journal Voucher edited successfully";
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Edited by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherPreview))]
        public async Task<IActionResult> Printed(int id, CancellationToken cancellationToken)
        {
            var cv = await _unitOfWork.FilprideJournalVoucher.GetAsync(x => x.JournalVoucherHeaderId == id, cancellationToken);

            if (cv == null)
            {
                return NotFound();
            }

            if (cv.IsPrinted == false)
            {
                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Printed original copy of journal voucher# {cv.JournalVoucherHeaderNo}", "Journal Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                cv.IsPrinted = true;
                await _unitOfWork.SaveAsync(cancellationToken);
            }
            else
            {
                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Printed re-printed copy of journal voucher# {cv.JournalVoucherHeaderNo}", "Journal Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording
            }
            return RedirectToAction(nameof(Print), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GetJournalVoucherList(
            [FromForm] DataTablesParameters parameters,
            DateTime? dateFrom,
            DateTime? dateTo,
            CancellationToken cancellationToken)
        {
            try
            {

                var journalVoucherHeaders = await _unitOfWork.FilprideJournalVoucher
                    .GetAllAsync(jv => jv.Type == nameof(DocumentType.Documented), cancellationToken);

                // Apply firstDayOfNextMonth range filter if provided
                if (dateFrom.HasValue)
                {
                    journalVoucherHeaders = journalVoucherHeaders
                        .Where(s => s.Date >= DateOnly.FromDateTime(dateFrom.Value))
                        .ToList();
                }

                if (dateTo.HasValue)
                {
                    journalVoucherHeaders = journalVoucherHeaders
                        .Where(s => s.Date <= DateOnly.FromDateTime(dateTo.Value))
                        .ToList();
                }

                // Apply search filter if provided
                if (!string.IsNullOrEmpty(parameters.Search.Value))
                {
                    var searchValue = parameters.Search.Value.ToLower();

                    journalVoucherHeaders = journalVoucherHeaders
                        .Where(s =>
                            (s.JournalVoucherHeaderNo != null && s.JournalVoucherHeaderNo.ToLower().Contains(searchValue)) ||
                            s.Date.ToString(SD.Date_Format).ToLower().Contains(searchValue) ||
                            (s.CheckVoucherHeader?.CheckVoucherHeaderNo != null && s.CheckVoucherHeader.CheckVoucherHeaderNo.ToLower().Contains(searchValue)) ||
                            (s.CRNo != null && s.CRNo.ToLower().Contains(searchValue)) ||
                            (s.JVReason != null && s.JVReason.ToLower().Contains(searchValue)) ||
                            (s.CreatedBy != null && s.CreatedBy.ToLower().Contains(searchValue)) ||
                            s.Status.ToLower().Contains(searchValue)
                        )
                        .ToList();
                }

                // Apply sorting if provided
                if (parameters.Order?.Count > 0)
                {
                    var orderColumn = parameters.Order[0];
                    var columnName = parameters.Columns[orderColumn.Column].Data;
                    var sortDirection = orderColumn.Dir.ToLower() == "asc" ? "ascending" : "descending";

                    // Map frontend column names to actual entity property names
                    var columnMapping = new Dictionary<string, string>
            {
                { "journalVoucherHeaderNo", "JournalVoucherHeaderNo" },
                { "date", "Date" },
                { "checkVoucherHeaderNo", "CheckVoucherHeader.CheckVoucherHeaderNo" },
                { "crNo", "CRNo" },
                { "jvReason", "JVReason" },
                { "createdBy", "CreatedBy" },
                { "status", "Status" },
                { "isPosted", "Status" }
            };

                    // Get the actual property name
                    var actualColumnName = columnMapping.ContainsKey(columnName)
                        ? columnMapping[columnName]
                        : columnName;

                    journalVoucherHeaders = journalVoucherHeaders
                        .AsQueryable()
                        .OrderBy($"{actualColumnName} {sortDirection}")
                        .ToList();
                }

                var totalRecords = journalVoucherHeaders.Count();

                // Apply pagination - HANDLE -1 FOR "ALL"
                IEnumerable<FilprideJournalVoucherHeader> pagedJournalVoucherHeaders;

                if (parameters.Length == -1)
                {
                    // "All" selected - return all records
                    pagedJournalVoucherHeaders = journalVoucherHeaders;
                }
                else
                {
                    // Normal pagination
                    pagedJournalVoucherHeaders = journalVoucherHeaders
                        .Skip(parameters.Start)
                        .Take(parameters.Length);
                }

                var pagedData = pagedJournalVoucherHeaders
                    .Select(x => new
                    {
                        x.JournalVoucherHeaderId,
                        x.JournalVoucherHeaderNo,
                        x.Date,
                        checkVoucherHeaderNo = x.CheckVoucherHeader?.CheckVoucherHeaderNo,
                        x.CRNo,
                        x.JVReason,
                        x.CreatedBy,
                        x.Status,
                        // Include status flags for badge rendering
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
                _logger.LogError(ex, "Failed to get journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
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
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }

            var recordIds = selectedRecord.Split(',').Select(int.Parse).ToList();

            // Retrieve the selected invoices from the database
            var selectedList = await _dbContext.FilprideJournalVoucherHeaders
                .Where(jv => recordIds.Contains(jv.JournalVoucherHeaderId))
                .Include(jv => jv.CheckVoucherHeader)
                .ThenInclude(cv => cv!.Supplier)
                .OrderBy(jv => jv.JournalVoucherHeaderNo)
                .ToListAsync();

            // Create the Excel package
            using (var package = new ExcelPackage())
            {
                // Add a new worksheet to the Excel package

                #region -- Purchase Order Table Header --

                var worksheet3 = package.Workbook.Worksheets.Add("PurchaseOrder");

                worksheet3.Cells["A1"].Value = "Date";
                worksheet3.Cells["B1"].Value = "Terms";
                worksheet3.Cells["C1"].Value = "Quantity";
                worksheet3.Cells["D1"].Value = "Price";
                worksheet3.Cells["E1"].Value = "Amount";
                worksheet3.Cells["F1"].Value = "FinalPrice";
                worksheet3.Cells["G1"].Value = "QuantityReceived";
                worksheet3.Cells["H1"].Value = "IsReceived";
                worksheet3.Cells["I1"].Value = "ReceivedDate";
                worksheet3.Cells["J1"].Value = "Remarks";
                worksheet3.Cells["K1"].Value = "CreatedBy";
                worksheet3.Cells["L1"].Value = "CreatedDate";
                worksheet3.Cells["M1"].Value = "IsClosed";
                worksheet3.Cells["N1"].Value = "CancellationRemarks";
                worksheet3.Cells["O1"].Value = "OriginalProductId";
                worksheet3.Cells["P1"].Value = "OriginalSeriesNumber";
                worksheet3.Cells["Q1"].Value = "OriginalSupplierId";
                worksheet3.Cells["R1"].Value = "OriginalDocumentId";
                worksheet3.Cells["S1"].Value = "PostedBy";
                worksheet3.Cells["T1"].Value = "PostedDate";
                worksheet3.Cells["U1"].Value = "EditedBy";
                worksheet3.Cells["V1"].Value = "EditedDate";
                worksheet3.Cells["W1"].Value = "CanceledBy";
                worksheet3.Cells["X1"].Value = "CanceledDate";
                worksheet3.Cells["Y1"].Value = "VoidedBy";
                worksheet3.Cells["Z1"].Value = "VoidedDate";
                worksheet3.Cells["AA1"].Value = "SupplierName";
                worksheet3.Cells["AB1"].Value = "SupplierAddress";
                worksheet3.Cells["AC1"].Value = "SupplierTin";
                worksheet3.Cells["AD1"].Value = "ProductName";
                worksheet3.Cells["AE1"].Value = "SupplierSalesOrderNo";
                worksheet3.Cells["AF1"].Value = "Status";
                worksheet3.Cells["AG1"].Value = "IsSubPo";
                worksheet3.Cells["AH1"].Value = "SubPoSeries";
                worksheet3.Cells["AI1"].Value = "CustomerId";
                worksheet3.Cells["AJ1"].Value = "OldPoNo";
                worksheet3.Cells["AK1"].Value = "TriggerDate";
                worksheet3.Cells["AL1"].Value = "UnTriggeredQuantity";
                worksheet3.Cells["AM1"].Value = "PickUpPointId";
                worksheet3.Cells["AN1"].Value = "VatType";
                worksheet3.Cells["AO1"].Value = "TaxType";
                worksheet3.Cells["AP1"].Value = "TypeOfPurchase";

                #endregion -- Purchase Order Table Header --

                #region -- Receiving Report Table Header --

                var worksheet4 = package.Workbook.Worksheets.Add("ReceivingReport");

                worksheet4.Cells["A1"].Value = "Date";
                worksheet4.Cells["B1"].Value = "DueDate";
                worksheet4.Cells["C1"].Value = "SupplierInvoiceNumber";
                worksheet4.Cells["D1"].Value = "SupplierInvoiceDate";
                worksheet4.Cells["E1"].Value = "TruckOrVessels";
                worksheet4.Cells["F1"].Value = "QuantityDelivered";
                worksheet4.Cells["G1"].Value = "QuantityReceived";
                worksheet4.Cells["H1"].Value = "GainOrLoss";
                worksheet4.Cells["I1"].Value = "Amount";
                worksheet4.Cells["J1"].Value = "OtherRef";
                worksheet4.Cells["K1"].Value = "Remarks";
                worksheet4.Cells["L1"].Value = "AmountPaid";
                worksheet4.Cells["M1"].Value = "IsPaid";
                worksheet4.Cells["N1"].Value = "PaidDate";
                worksheet4.Cells["O1"].Value = "CanceledQuantity";
                worksheet4.Cells["P1"].Value = "CreatedBy";
                worksheet4.Cells["Q1"].Value = "CreatedDate";
                worksheet4.Cells["R1"].Value = "CancellationRemarks";
                worksheet4.Cells["S1"].Value = "ReceivedDate";
                worksheet4.Cells["T1"].Value = "OriginalPOId";
                worksheet4.Cells["U1"].Value = "OriginalSeriesNumber";
                worksheet4.Cells["V1"].Value = "OriginalDocumentId";
                worksheet4.Cells["W1"].Value = "PostedBy";
                worksheet4.Cells["X1"].Value = "PostedDate";
                worksheet4.Cells["Y1"].Value = "EditedBy";
                worksheet4.Cells["Z1"].Value = "EditedDate";
                worksheet4.Cells["AA1"].Value = "CanceledBy";
                worksheet4.Cells["AB1"].Value = "CanceledDate";
                worksheet4.Cells["AC1"].Value = "VoidedBy";
                worksheet4.Cells["AD1"].Value = "VoidedDate";
                worksheet4.Cells["AE1"].Value = "SupplierDrNo";
                worksheet4.Cells["AF1"].Value = "WithdrawalCertificate";
                worksheet4.Cells["AG1"].Value = "AuthorityToLoadNo";
                worksheet4.Cells["AH1"].Value = "DeliveryReceiptId";
                worksheet4.Cells["AI1"].Value = "Status";
                worksheet4.Cells["AJ1"].Value = "IsCostUpdated";
                worksheet4.Cells["AK1"].Value = "OldRRNo";
                worksheet4.Cells["AL1"].Value = "CostBasedOnSoa";
                worksheet4.Cells["AM1"].Value = "TaxPercentage";

                #endregion -- Receiving Report Table Header --

                #region -- Check Voucher Header Table Header --

                var worksheet5 = package.Workbook.Worksheets.Add("CheckVoucherHeader");

                worksheet5.Cells["A1"].Value = "TransactionDate";
                worksheet5.Cells["B1"].Value = "ReceivingReportNo";
                worksheet5.Cells["C1"].Value = "SalesInvoiceNo";
                worksheet5.Cells["D1"].Value = "PurchaseOrderNo";
                worksheet5.Cells["E1"].Value = "Particulars";
                worksheet5.Cells["F1"].Value = "CheckNo";
                worksheet5.Cells["G1"].Value = "Category";
                worksheet5.Cells["H1"].Value = "Payee";
                worksheet5.Cells["I1"].Value = "CheckDate";
                worksheet5.Cells["J1"].Value = "StartDate";
                worksheet5.Cells["K1"].Value = "EndDate";
                worksheet5.Cells["L1"].Value = "NumberOfMonths";
                worksheet5.Cells["M1"].Value = "NumberOfMonthsCreated";
                worksheet5.Cells["N1"].Value = "LastCreatedDate";
                worksheet5.Cells["O1"].Value = "AmountPerMonth";
                worksheet5.Cells["P1"].Value = "IsComplete";
                worksheet5.Cells["Q1"].Value = "AccruedType";
                worksheet5.Cells["R1"].Value = "Reference";
                worksheet5.Cells["S1"].Value = "CreatedBy";
                worksheet5.Cells["T1"].Value = "CreatedDate";
                worksheet5.Cells["U1"].Value = "Total";
                worksheet5.Cells["V1"].Value = "Amount";
                worksheet5.Cells["W1"].Value = "CheckAmount";
                worksheet5.Cells["X1"].Value = "CVType";
                worksheet5.Cells["Y1"].Value = "AmountPaid";
                worksheet5.Cells["Z1"].Value = "IsPaid";
                worksheet5.Cells["AA1"].Value = "CancellationRemarks";
                worksheet5.Cells["AB1"].Value = "OriginalBankId";
                worksheet5.Cells["AC1"].Value = "OriginalSeriesNumber";
                worksheet5.Cells["AD1"].Value = "OriginalSupplierId";
                worksheet5.Cells["AE1"].Value = "OriginalDocumentId";
                worksheet5.Cells["AF1"].Value = "PostedBy";
                worksheet5.Cells["AG1"].Value = "PostedDate";
                worksheet5.Cells["AH1"].Value = "EditedBy";
                worksheet5.Cells["AI1"].Value = "EditedDate";
                worksheet5.Cells["AJ1"].Value = "CanceledBy";
                worksheet5.Cells["AK1"].Value = "CanceledDate";
                worksheet5.Cells["AL1"].Value = "VoidedBy";
                worksheet5.Cells["AM1"].Value = "VoidedDate";
                worksheet5.Cells["AN1"].Value = "OldCvNo";
                worksheet5.Cells["AO1"].Value = "SupplierName";
                worksheet5.Cells["AP1"].Value = "BankAccountName";
                worksheet5.Cells["AQ1"].Value = "BankAccountNumber";
                worksheet5.Cells["AR1"].Value = "Status";
                worksheet5.Cells["AS1"].Value = "IsDocumentedByOtherCompany";
                worksheet5.Cells["AT1"].Value = "DocumentedByCompanyName";
                worksheet5.Cells["AU1"].Value = "SupportingFileSavedFileName";
                worksheet5.Cells["AV1"].Value = "SupportingFileSavedUrl";
                worksheet5.Cells["AW1"].Value = "DcpDate";
                worksheet5.Cells["AX1"].Value = "DcrDate";
                worksheet5.Cells["AY1"].Value = "IsAdvances";
                worksheet5.Cells["AZ1"].Value = "IsEmployeeAdvance";
                worksheet5.Cells["BA1"].Value = "Address";
                worksheet5.Cells["BB1"].Value = "Tin";
                worksheet5.Cells["BC1"].Value = "VatType";
                worksheet5.Cells["BD1"].Value = "TaxType";
                worksheet5.Cells["BE1"].Value = "TaxPercent";
                worksheet5.Cells["BF1"].Value = "IsPayroll";
                worksheet5.Cells["BG1"].Value = "LiquidationDate";
                worksheet5.Cells["BH1"].Value = "ApprovedBy";
                worksheet5.Cells["BI1"].Value = "ApprovedDate";

                #endregion -- Check Voucher Header Table Header --

                #region -- Check Voucher Details Table Header --

                var worksheet6 = package.Workbook.Worksheets.Add("CheckVoucherDetails");

                worksheet6.Cells["A1"].Value = "AccountNo";
                worksheet6.Cells["B1"].Value = "AccountName";
                worksheet6.Cells["C1"].Value = "TransactionNo";
                worksheet6.Cells["D1"].Value = "Debit";
                worksheet6.Cells["E1"].Value = "Credit";
                worksheet6.Cells["F1"].Value = "CVHeaderId";
                worksheet6.Cells["G1"].Value = "OriginalDocumentId";
                worksheet6.Cells["H1"].Value = "Amount";
                worksheet6.Cells["I1"].Value = "AmountPaid";
                worksheet6.Cells["J1"].Value = "SupplierId";
                worksheet6.Cells["K1"].Value = "EwtPercent";
                worksheet6.Cells["L1"].Value = "IsUserSelected";
                worksheet6.Cells["M1"].Value = "IsVatable";
                worksheet6.Cells["N1"].Value = "IsDisplayEntry";
                worksheet6.Cells["O1"].Value = "SubAccountType";
                worksheet6.Cells["P1"].Value = "SubAccountId";
                worksheet6.Cells["Q1"].Value = "SubAccountName";

                #endregion -- Check Voucher Details Table Header --

                #region -- Check Voucher Trade Payments Table Header --

                var worksheet7 = package.Workbook.Worksheets.Add("CheckVoucherTradePayments");

                worksheet7.Cells["A1"].Value = "Id";
                worksheet7.Cells["B1"].Value = "DocumentId";
                worksheet7.Cells["C1"].Value = "DocumentType";
                worksheet7.Cells["D1"].Value = "CheckVoucherId";
                worksheet7.Cells["E1"].Value = "AmountPaid";

                #endregion -- Check Voucher Trade Payments Table Header --

                #region -- Check Voucher Multiple Payment Table Header --

                var worksheet8 = package.Workbook.Worksheets.Add("MultipleCheckVoucherPayments");

                worksheet8.Cells["A1"].Value = "Id";
                worksheet8.Cells["B1"].Value = "CheckVoucherHeaderPaymentId";
                worksheet8.Cells["C1"].Value = "CheckVoucherHeaderInvoiceId";
                worksheet8.Cells["D1"].Value = "AmountPaid";

                #endregion -- Check Voucher Multiple Payment Table Header --

                #region -- Journal Voucher Header Table Header --

                var worksheet = package.Workbook.Worksheets.Add("JournalVoucherHeader");

                worksheet.Cells["A1"].Value = "TransactionDate";
                worksheet.Cells["B1"].Value = "Reference";
                worksheet.Cells["C1"].Value = "Particulars";
                worksheet.Cells["D1"].Value = "CRNo";
                worksheet.Cells["E1"].Value = "JVReason";
                worksheet.Cells["F1"].Value = "CreatedBy";
                worksheet.Cells["G1"].Value = "CreatedDate";
                worksheet.Cells["H1"].Value = "CancellationRemarks";
                worksheet.Cells["I1"].Value = "OriginalCVId";
                worksheet.Cells["J1"].Value = "OriginalSeriesNumber";
                worksheet.Cells["K1"].Value = "OriginalDocumentId";
                worksheet.Cells["L1"].Value = "PostedBy";
                worksheet.Cells["M1"].Value = "PostedDate";
                worksheet.Cells["N1"].Value = "EditedBy";
                worksheet.Cells["O1"].Value = "EditedDate";
                worksheet.Cells["P1"].Value = "CanceledBy";
                worksheet.Cells["Q1"].Value = "CanceledDate";
                worksheet.Cells["R1"].Value = "VoidedBy";
                worksheet.Cells["S1"].Value = "VoidedDate";
                worksheet.Cells["T1"].Value = "Status";
                worksheet.Cells["U1"].Value = "JvType";
                worksheet.Cells["V1"].Value = "ApprovedBy";
                worksheet.Cells["W1"].Value = "ApprovedDate";
                worksheet.Cells["X1"].Value = "Payee";
                worksheet.Cells["Y1"].Value = "AutoReverseNextMonth";
                worksheet.Cells["Z1"].Value = "SupplierAddress";
                worksheet.Cells["AA1"].Value = "SupplierTin";
                worksheet.Cells["AB1"].Value = "Category";
                worksheet.Cells["AC1"].Value = "SupplierId";

                #endregion -- Journal Voucher Header Table Header --

                #region -- Journal Voucher Details Table Header --

                var worksheet2 = package.Workbook.Worksheets.Add("JournalVoucherDetails");

                worksheet2.Cells["A1"].Value = "AccountNo";
                worksheet2.Cells["B1"].Value = "AccountName";
                worksheet2.Cells["C1"].Value = "TransactionNo";
                worksheet2.Cells["D1"].Value = "Debit";
                worksheet2.Cells["E1"].Value = "Credit";
                worksheet2.Cells["F1"].Value = "JVHeaderId";
                worksheet2.Cells["G1"].Value = "OriginalDocumentId";
                worksheet2.Cells["H1"].Value = "SubAccountType";
                worksheet2.Cells["I1"].Value = "SubAccountId";
                worksheet2.Cells["J1"].Value = "SubAccountName";

                #endregion -- Journal Voucher Details Table Header --

                #region -- Journal Voucher Header Export --

                int row = 2;

                foreach (var item in selectedList)
                {
                    worksheet.Cells[row, 1].Value = item.Date.ToString("yyyy-MM-dd");
                    worksheet.Cells[row, 2].Value = item.References;
                    worksheet.Cells[row, 3].Value = item.Particulars;
                    worksheet.Cells[row, 4].Value = item.CRNo;
                    worksheet.Cells[row, 5].Value = item.JVReason;
                    worksheet.Cells[row, 6].Value = item.CreatedBy;
                    worksheet.Cells[row, 7].Value = item.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                    worksheet.Cells[row, 8].Value = item.CancellationRemarks;
                    worksheet.Cells[row, 9].Value = item.CVId;
                    worksheet.Cells[row, 10].Value = item.JournalVoucherHeaderNo;
                    worksheet.Cells[row, 11].Value = item.JournalVoucherHeaderId;
                    worksheet.Cells[row, 12].Value = item.PostedBy;
                    worksheet.Cells[row, 13].Value = item.PostedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 14].Value = item.EditedBy;
                    worksheet.Cells[row, 15].Value = item.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 16].Value = item.CanceledBy;
                    worksheet.Cells[row, 17].Value = item.CanceledDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 18].Value = item.VoidedBy;
                    worksheet.Cells[row, 19].Value = item.VoidedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 20].Value = item.Status;
                    worksheet.Cells[row, 21].Value = item.JvType;
                    worksheet.Cells[row, 22].Value = item.ApprovedBy;
                    worksheet.Cells[row, 23].Value = item.ApprovedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 24].Value = item.Payee;
                    worksheet.Cells[row, 25].Value = item.AutoReverseNextMonth;
                    worksheet.Cells[row, 26].Value = item.CheckVoucherHeader?.Supplier?.SupplierAddress;
                    worksheet.Cells[row, 27].Value = item.CheckVoucherHeader?.Supplier?.SupplierTin;
                    worksheet.Cells[row, 28].Value = item.CheckVoucherHeader?.Category;
                    worksheet.Cells[row, 29].Value = item.CheckVoucherHeader?.SupplierId;

                    row++;
                }

                #endregion -- Journal Voucher Header Export --

                #region -- Check Voucher Header Export (Non-Trade Payment or Trade Payment)--

                int cvhRow = 2;
                var currentCvTradeAndInvoicing = "";

                foreach (var item in selectedList)
                {
                    if (item.CheckVoucherHeader == null)
                    {
                        continue;
                    }
                    if (item.CheckVoucherHeader.CheckVoucherHeaderNo == currentCvTradeAndInvoicing)
                    {
                        continue;
                    }

                    currentCvTradeAndInvoicing = item.CheckVoucherHeader.CheckVoucherHeaderNo;
                    worksheet5.Cells[cvhRow, 1].Value = item.CheckVoucherHeader.Date.ToString("yyyy-MM-dd");
                    if (item.CheckVoucherHeader.RRNo != null && !item.CheckVoucherHeader.RRNo.Contains(null))
                    {
                        worksheet5.Cells[cvhRow, 2].Value = string.Join(", ", item.CheckVoucherHeader.RRNo.Select(rrNo => rrNo.ToString()));
                    }
                    if (item.CheckVoucherHeader.SINo != null && !item.CheckVoucherHeader.SINo.Contains(null))
                    {
                        worksheet5.Cells[cvhRow, 3].Value = string.Join(", ", item.CheckVoucherHeader.SINo.Select(siNo => siNo.ToString()));
                    }
                    if (item.CheckVoucherHeader.PONo != null && !item.CheckVoucherHeader.PONo.Contains(null))
                    {
                        worksheet5.Cells[cvhRow, 4].Value = string.Join(", ", item.CheckVoucherHeader.PONo.Select(poNo => poNo.ToString()));
                    }

                    worksheet5.Cells[cvhRow, 5].Value = item.CheckVoucherHeader.Particulars;
                    worksheet5.Cells[cvhRow, 6].Value = item.CheckVoucherHeader.CheckNo;
                    worksheet5.Cells[cvhRow, 7].Value = item.CheckVoucherHeader.Category;
                    worksheet5.Cells[cvhRow, 8].Value = item.CheckVoucherHeader.Payee;
                    worksheet5.Cells[cvhRow, 9].Value = item.CheckVoucherHeader.CheckDate?.ToString("yyyy-MM-dd");
                    worksheet5.Cells[cvhRow, 18].Value = item.CheckVoucherHeader.Reference;
                    worksheet5.Cells[cvhRow, 19].Value = item.CheckVoucherHeader.CreatedBy;
                    worksheet5.Cells[cvhRow, 20].Value = item.CheckVoucherHeader.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                    worksheet5.Cells[cvhRow, 21].Value = item.CheckVoucherHeader.Total;
                    if (item.CheckVoucherHeader.Amount != null)
                    {
                        worksheet5.Cells[cvhRow, 22].Value = string.Join(" ", item.CheckVoucherHeader.Amount.Select(amount => amount.ToString("N4")));
                    }
                    worksheet5.Cells[cvhRow, 23].Value = item.CheckVoucherHeader.CheckAmount;
                    worksheet5.Cells[cvhRow, 24].Value = item.CheckVoucherHeader.CvType;
                    worksheet5.Cells[cvhRow, 25].Value = item.CheckVoucherHeader.AmountPaid;
                    worksheet5.Cells[cvhRow, 26].Value = item.CheckVoucherHeader.IsPaid;
                    worksheet5.Cells[cvhRow, 27].Value = item.CheckVoucherHeader.CancellationRemarks;
                    worksheet5.Cells[cvhRow, 28].Value = item.CheckVoucherHeader.BankId;
                    worksheet5.Cells[cvhRow, 29].Value = item.CheckVoucherHeader.CheckVoucherHeaderNo;
                    worksheet5.Cells[cvhRow, 30].Value = item.CheckVoucherHeader.SupplierId;
                    worksheet5.Cells[cvhRow, 31].Value = item.CheckVoucherHeader.CheckVoucherHeaderId;
                    worksheet5.Cells[cvhRow, 32].Value = item.CheckVoucherHeader.PostedBy;
                    worksheet5.Cells[cvhRow, 33].Value = item.CheckVoucherHeader.PostedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet5.Cells[cvhRow, 34].Value = item.CheckVoucherHeader.EditedBy;
                    worksheet5.Cells[cvhRow, 35].Value = item.CheckVoucherHeader.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet5.Cells[cvhRow, 36].Value = item.CheckVoucherHeader.CanceledBy;
                    worksheet5.Cells[cvhRow, 37].Value = item.CheckVoucherHeader.CanceledDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet5.Cells[cvhRow, 38].Value = item.CheckVoucherHeader.VoidedBy;
                    worksheet5.Cells[cvhRow, 39].Value = item.CheckVoucherHeader.VoidedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet5.Cells[cvhRow, 40].Value = item.CheckVoucherHeader.OldCvNo;
                    worksheet5.Cells[cvhRow, 41].Value = item.CheckVoucherHeader.SupplierName;
                    worksheet5.Cells[cvhRow, 42].Value = item.CheckVoucherHeader.BankAccountName;
                    worksheet5.Cells[cvhRow, 43].Value = item.CheckVoucherHeader.BankAccountNumber;
                    worksheet5.Cells[cvhRow, 44].Value = item.CheckVoucherHeader.Status;
                    worksheet5.Cells[cvhRow, 45].Value = item.CheckVoucherHeader.IsDocumentedByOtherCompany;
                    worksheet5.Cells[cvhRow, 46].Value = item.CheckVoucherHeader.DocumentedByCompanyName;
                    worksheet5.Cells[cvhRow, 47].Value = item.CheckVoucherHeader.SupportingFileSavedFileName;
                    worksheet5.Cells[cvhRow, 48].Value = item.CheckVoucherHeader.SupportingFileSavedUrl;
                    worksheet5.Cells[cvhRow, 49].Value = item.CheckVoucherHeader.DcpDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet5.Cells[cvhRow, 50].Value = item.CheckVoucherHeader.DcrDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet5.Cells[cvhRow, 51].Value = item.CheckVoucherHeader.IsAdvances;
                    worksheet5.Cells[cvhRow, 52].Value = item.CheckVoucherHeader.IsEmployeeAdvance;
                    worksheet5.Cells[cvhRow, 53].Value = item.CheckVoucherHeader.Address;
                    worksheet5.Cells[cvhRow, 54].Value = item.CheckVoucherHeader.Tin;
                    worksheet5.Cells[cvhRow, 55].Value = item.CheckVoucherHeader.VatType;
                    worksheet5.Cells[cvhRow, 56].Value = item.CheckVoucherHeader.TaxType;
                    worksheet5.Cells[cvhRow, 57].Value = item.CheckVoucherHeader.TaxPercent;
                    worksheet5.Cells[cvhRow, 58].Value = item.CheckVoucherHeader.IsPayroll;
                    worksheet5.Cells[cvhRow, 59].Value = item.CheckVoucherHeader.LiquidationDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet5.Cells[cvhRow, 60].Value = item.CheckVoucherHeader.ApprovedBy;
                    worksheet5.Cells[cvhRow, 61].Value = item.CheckVoucherHeader.ApprovedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;

                    cvhRow++;
                }

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => recordIds.Contains(cv.CheckVoucherId) && cv.DocumentType == "RR")
                    .ToListAsync();

                int cvRow = 2;
                foreach (var payment in getCheckVoucherTradePayment)
                {
                    worksheet7.Cells[cvRow, 1].Value = payment.Id;
                    worksheet7.Cells[cvRow, 2].Value = payment.DocumentId;
                    worksheet7.Cells[cvRow, 3].Value = payment.DocumentType;
                    worksheet7.Cells[cvRow, 4].Value = payment.CheckVoucherId;
                    worksheet7.Cells[cvRow, 5].Value = payment.AmountPaid;

                    cvRow++;
                }

                #endregion -- Check Voucher Header Export (Non-Trade Payment or Trade Payment)--

                #region -- Check Voucher Header Export (Payment) --

                var cvReference = selectedList.Select(item => item.CheckVoucherHeader!.Reference).ToList();

                var checkVoucherInvoice = (await _unitOfWork.FilprideCheckVoucher
                        .GetAllAsync(cvh => cvh.CheckVoucherHeaderNo != null))
                    .Where(cvh => cvh.CheckVoucherHeaderNo != null &&
                                  cvh.CheckVoucherHeaderNo
                                      .Split(',', StringSplitOptions.TrimEntries)
                                      .Any(r => cvReference.Contains(r)))
                    .ToList();

                var currentCvPayment = "";
                foreach (var item in checkVoucherInvoice)
                {
                    if (item.CheckVoucherHeaderNo == currentCvPayment)
                    {
                        continue;
                    }

                    currentCvPayment = item.CheckVoucherHeaderNo;
                    worksheet5.Cells[cvhRow, 1].Value = item.Date.ToString("yyyy-MM-dd");
                    if (item.RRNo != null && !item.RRNo.Contains(null))
                    {
                        worksheet5.Cells[cvhRow, 2].Value = string.Join(", ", item.RRNo.Select(rrNo => rrNo.ToString()));
                    }
                    if (item.SINo != null && !item.SINo.Contains(null))
                    {
                        worksheet5.Cells[cvhRow, 3].Value = string.Join(", ", item.SINo.Select(siNo => siNo.ToString()));
                    }
                    if (item.PONo != null && !item.PONo.Contains(null))
                    {
                        worksheet5.Cells[cvhRow, 4].Value = string.Join(", ", item.PONo.Select(poNo => poNo.ToString()));
                    }

                    worksheet5.Cells[cvhRow, 5].Value = item.Particulars;
                    worksheet5.Cells[cvhRow, 6].Value = item.CheckNo;
                    worksheet5.Cells[cvhRow, 7].Value = item.Category;
                    worksheet5.Cells[cvhRow, 8].Value = item.Payee;
                    worksheet5.Cells[cvhRow, 9].Value = item.CheckDate?.ToString("yyyy-MM-dd");
                    worksheet5.Cells[cvhRow, 18].Value = item.Reference;
                    worksheet5.Cells[cvhRow, 19].Value = item.CreatedBy;
                    worksheet5.Cells[cvhRow, 20].Value = item.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                    worksheet5.Cells[cvhRow, 21].Value = item.Total;
                    if (item.Amount != null)
                    {
                        worksheet5.Cells[cvhRow, 22].Value = string.Join(" ", item.Amount.Select(amount => amount.ToString("N4")));
                    }
                    worksheet5.Cells[cvhRow, 23].Value = item.CheckAmount;
                    worksheet5.Cells[cvhRow, 24].Value = item.CvType;
                    worksheet5.Cells[cvhRow, 25].Value = item.AmountPaid;
                    worksheet5.Cells[cvhRow, 26].Value = item.IsPaid;
                    worksheet5.Cells[cvhRow, 27].Value = item.CancellationRemarks;
                    worksheet5.Cells[cvhRow, 28].Value = item.BankId;
                    worksheet5.Cells[cvhRow, 29].Value = item.CheckVoucherHeaderNo;
                    worksheet5.Cells[cvhRow, 30].Value = item.SupplierId;
                    worksheet5.Cells[cvhRow, 31].Value = item.CheckVoucherHeaderId;
                    worksheet5.Cells[cvhRow, 32].Value = item.PostedBy;
                    worksheet5.Cells[cvhRow, 33].Value = item.PostedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet5.Cells[cvhRow, 34].Value = item.EditedBy;
                    worksheet5.Cells[cvhRow, 35].Value = item.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet5.Cells[cvhRow, 36].Value = item.CanceledBy;
                    worksheet5.Cells[cvhRow, 37].Value = item.CanceledDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet5.Cells[cvhRow, 38].Value = item.VoidedBy;
                    worksheet5.Cells[cvhRow, 39].Value = item.VoidedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet5.Cells[cvhRow, 40].Value = item.OldCvNo;
                    worksheet5.Cells[cvhRow, 41].Value = item.SupplierName;
                    worksheet5.Cells[cvhRow, 42].Value = item.BankAccountName;
                    worksheet5.Cells[cvhRow, 43].Value = item.BankAccountNumber;
                    worksheet5.Cells[cvhRow, 44].Value = item.Status;
                    worksheet5.Cells[cvhRow, 45].Value = item.IsDocumentedByOtherCompany;
                    worksheet5.Cells[cvhRow, 46].Value = item.DocumentedByCompanyName;
                    worksheet5.Cells[cvhRow, 47].Value = item.SupportingFileSavedFileName;
                    worksheet5.Cells[cvhRow, 48].Value = item.SupportingFileSavedUrl;
                    worksheet5.Cells[cvhRow, 49].Value = item.DcpDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet5.Cells[cvhRow, 50].Value = item.DcrDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet5.Cells[cvhRow, 51].Value = item.IsAdvances;
                    worksheet5.Cells[cvhRow, 52].Value = item.IsEmployeeAdvance;
                    worksheet5.Cells[cvhRow, 53].Value = item.Address;
                    worksheet5.Cells[cvhRow, 54].Value = item.Tin;
                    worksheet5.Cells[cvhRow, 55].Value = item.VatType;
                    worksheet5.Cells[cvhRow, 56].Value = item.TaxType;
                    worksheet5.Cells[cvhRow, 57].Value = item.TaxPercent;
                    worksheet5.Cells[cvhRow, 58].Value = item.IsPayroll;
                    worksheet5.Cells[cvhRow, 59].Value = item.LiquidationDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet5.Cells[cvhRow, 60].Value = item.ApprovedBy;
                    worksheet5.Cells[cvhRow, 61].Value = item.ApprovedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;

                    cvhRow++;
                }

                #endregion -- Check Voucher Header Export (Payment) --

                #region -- Get Check Voucher Multiple Payment --

                var cvNos = selectedList.Select(item => item.CheckVoucherHeader!.CheckVoucherHeaderNo).ToList();
                var checkVoucherPayment = await _unitOfWork.FilprideCheckVoucher
                    .GetAllAsync(cvh => cvh.Reference != null && cvNos.Contains(cvh.CheckVoucherHeaderNo));
                var cvPaymentId = checkVoucherPayment.Select(cvn => cvn.CheckVoucherHeaderId).ToList();
                var getCheckVoucherMultiplePayment = await _dbContext.FilprideMultipleCheckVoucherPayments
                    .Where(cv => cvPaymentId.Contains(cv.CheckVoucherHeaderPaymentId))
                    .ToListAsync();

                int cvn = 2;
                foreach (var payment in getCheckVoucherMultiplePayment)
                {
                    worksheet8.Cells[cvn, 1].Value = payment.Id;
                    worksheet8.Cells[cvn, 2].Value = payment.CheckVoucherHeaderPaymentId;
                    worksheet8.Cells[cvn, 3].Value = payment.CheckVoucherHeaderInvoiceId;
                    worksheet8.Cells[cvn, 4].Value = payment.AmountPaid;

                    cvn++;
                }

                #endregion -- Get Check Voucher Multiple Payment --

                #region -- Journal Voucher Details Export --

                var jvNos = selectedList.Select(item => item.JournalVoucherHeaderNo).ToList();

                var getJvDetails = await _dbContext.FilprideJournalVoucherDetails
                    .Where(jvd => jvNos.Contains(jvd.TransactionNo))
                    .OrderBy(jvd => jvd.JournalVoucherDetailId)
                    .ToListAsync();

                int jvdRow = 2;

                foreach (var item in getJvDetails)
                {
                    worksheet2.Cells[jvdRow, 1].Value = item.AccountNo;
                    worksheet2.Cells[jvdRow, 2].Value = item.AccountName;
                    worksheet2.Cells[jvdRow, 3].Value = item.TransactionNo;
                    worksheet2.Cells[jvdRow, 4].Value = item.Debit;
                    worksheet2.Cells[jvdRow, 5].Value = item.Credit;
                    worksheet2.Cells[jvdRow, 6].Value = item.JournalVoucherHeaderId;
                    worksheet2.Cells[jvdRow, 7].Value = item.JournalVoucherDetailId;
                    worksheet2.Cells[jvdRow, 8].Value = item.SubAccountType?.ToString();
                    worksheet2.Cells[jvdRow, 9].Value = item.SubAccountId;
                    worksheet2.Cells[jvdRow, 10].Value = item.SubAccountName;

                    jvdRow++;
                }

                #endregion -- Journal Voucher Details Export --

                #region -- Check Voucher Details Export (Non-Trade or Trade Payment) --

                var getCvDetails = await _dbContext.FilprideCheckVoucherDetails
                    .Where(cvd => cvNos.Contains(cvd.TransactionNo))
                    .OrderBy(cvd => cvd.CheckVoucherHeaderId)
                    .ToListAsync();

                var cvdRow = 2;

                foreach (var item in getCvDetails)
                {
                    worksheet6.Cells[cvdRow, 1].Value = item.AccountNo;
                    worksheet6.Cells[cvdRow, 2].Value = item.AccountName;
                    worksheet6.Cells[cvdRow, 3].Value = item.TransactionNo;
                    worksheet6.Cells[cvdRow, 4].Value = item.Debit;
                    worksheet6.Cells[cvdRow, 5].Value = item.Credit;
                    worksheet6.Cells[cvdRow, 6].Value = item.CheckVoucherHeaderId;
                    worksheet6.Cells[cvdRow, 7].Value = item.CheckVoucherDetailId;
                    worksheet6.Cells[cvdRow, 8].Value = item.Amount;
                    worksheet6.Cells[cvdRow, 9].Value = item.AmountPaid;
                    worksheet6.Cells[cvdRow, 10].Value = item.SubAccountType == SubAccountType.Supplier ? item.SubAccountId : null;
                    worksheet6.Cells[cvdRow, 11].Value = item.EwtPercent;
                    worksheet6.Cells[cvdRow, 12].Value = item.IsUserSelected;
                    worksheet6.Cells[cvdRow, 13].Value = item.IsVatable;
                    worksheet6.Cells[cvdRow, 14].Value = item.IsDisplayEntry;
                    worksheet6.Cells[cvdRow, 15].Value = item.SubAccountType?.ToString();
                    worksheet6.Cells[cvdRow, 16].Value = item.SubAccountId;
                    worksheet6.Cells[cvdRow, 17].Value = item.SubAccountName;

                    cvdRow++;
                }

                #endregion -- Check Voucher Details Export (Non-Trade or Trade Payment) --

                #region -- Check Voucher Details Export (Payment) --

                var getCvPaymentDetails = await _dbContext.FilprideCheckVoucherDetails
                    .Where(cvd => checkVoucherInvoice.Select(cvh => cvh.CheckVoucherHeaderNo).Contains(cvd.TransactionNo))
                    .OrderBy(cvd => cvd.CheckVoucherHeaderId)
                    .ToListAsync();

                foreach (var item in getCvPaymentDetails)
                {
                    worksheet6.Cells[cvdRow, 1].Value = item.AccountNo;
                    worksheet6.Cells[cvdRow, 2].Value = item.AccountName;
                    worksheet6.Cells[cvdRow, 3].Value = item.TransactionNo;
                    worksheet6.Cells[cvdRow, 4].Value = item.Debit;
                    worksheet6.Cells[cvdRow, 5].Value = item.Credit;
                    worksheet6.Cells[cvdRow, 6].Value = item.CheckVoucherHeaderId;
                    worksheet6.Cells[cvdRow, 7].Value = item.CheckVoucherDetailId;
                    worksheet6.Cells[cvdRow, 8].Value = item.Amount;
                    worksheet6.Cells[cvdRow, 9].Value = item.AmountPaid;
                    worksheet6.Cells[cvdRow, 10].Value = item.SubAccountType == SubAccountType.Supplier ? item.SubAccountId : null;
                    worksheet6.Cells[cvdRow, 11].Value = item.EwtPercent;
                    worksheet6.Cells[cvdRow, 12].Value = item.IsUserSelected;
                    worksheet6.Cells[cvdRow, 13].Value = item.IsVatable;
                    worksheet6.Cells[cvdRow, 14].Value = item.IsDisplayEntry;
                    worksheet6.Cells[cvdRow, 15].Value = item.SubAccountType?.ToString();
                    worksheet6.Cells[cvdRow, 16].Value = item.SubAccountId;
                    worksheet6.Cells[cvdRow, 17].Value = item.SubAccountName;

                    cvdRow++;
                }

                #endregion -- Check Voucher Details Export (Payment) --

                #region -- Receving Report Export --

                var getReceivingReport = _dbContext.FilprideReceivingReports
                    .AsEnumerable()
                    .Where(rr => selectedList
                        .Select(item => item.CheckVoucherHeader?.RRNo)
                        .Any(rrs => rrs?.Contains(rr.ReceivingReportNo) == true))
                    .OrderBy(rr => rr.ReceivingReportNo)
                    .ToList();

                int rrRow = 2;
                var currentRr = "";

                foreach (var item in getReceivingReport)
                {
                    if (item.ReceivingReportNo == currentRr)
                    {
                        continue;
                    }

                    currentRr = item.ReceivingReportNo;
                    worksheet4.Cells[rrRow, 1].Value = item.Date.ToString("yyyy-MM-dd");
                    worksheet4.Cells[rrRow, 2].Value = item.DueDate.ToString("yyyy-MM-dd");
                    worksheet4.Cells[rrRow, 3].Value = item.SupplierInvoiceNumber;
                    worksheet4.Cells[rrRow, 4].Value = item.SupplierInvoiceDate;
                    worksheet4.Cells[rrRow, 5].Value = item.TruckOrVessels;
                    worksheet4.Cells[rrRow, 6].Value = item.QuantityDelivered;
                    worksheet4.Cells[rrRow, 7].Value = item.QuantityReceived;
                    worksheet4.Cells[rrRow, 8].Value = item.GainOrLoss;
                    worksheet4.Cells[rrRow, 9].Value = item.Amount;
                    worksheet4.Cells[rrRow, 10].Value = item.AuthorityToLoadNo;
                    worksheet4.Cells[rrRow, 11].Value = item.Remarks;
                    worksheet4.Cells[rrRow, 12].Value = item.AmountPaid;
                    worksheet4.Cells[rrRow, 13].Value = item.IsPaid;
                    worksheet4.Cells[rrRow, 14].Value = item.PaidDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                    worksheet4.Cells[rrRow, 15].Value = item.CanceledQuantity;
                    worksheet4.Cells[rrRow, 16].Value = item.CreatedBy;
                    worksheet4.Cells[rrRow, 17].Value = item.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                    worksheet4.Cells[rrRow, 18].Value = item.CancellationRemarks;
                    worksheet4.Cells[rrRow, 19].Value = item.ReceivedDate?.ToString("yyyy-MM-dd");
                    worksheet4.Cells[rrRow, 20].Value = item.POId;
                    worksheet4.Cells[rrRow, 21].Value = item.ReceivingReportNo;
                    worksheet4.Cells[rrRow, 22].Value = item.ReceivingReportId;
                    worksheet4.Cells[rrRow, 23].Value = item.PostedBy;
                    worksheet4.Cells[rrRow, 24].Value = item.PostedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet4.Cells[rrRow, 25].Value = item.EditedBy;
                    worksheet4.Cells[rrRow, 26].Value = item.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet4.Cells[rrRow, 27].Value = item.CanceledBy;
                    worksheet4.Cells[rrRow, 28].Value = item.CanceledDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet4.Cells[rrRow, 29].Value = item.VoidedBy;
                    worksheet4.Cells[rrRow, 30].Value = item.VoidedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet4.Cells[rrRow, 31].Value = item.SupplierDrNo;
                    worksheet4.Cells[rrRow, 32].Value = item.WithdrawalCertificate;
                    worksheet4.Cells[rrRow, 33].Value = item.AuthorityToLoadNo;
                    worksheet4.Cells[rrRow, 34].Value = item.DeliveryReceiptId;
                    worksheet4.Cells[rrRow, 35].Value = item.Status;
                    worksheet4.Cells[rrRow, 36].Value = item.IsCostUpdated;
                    worksheet4.Cells[rrRow, 37].Value = item.OldRRNo;
                    worksheet4.Cells[rrRow, 38].Value = item.CostBasedOnSoa;
                    worksheet4.Cells[rrRow, 39].Value = item.TaxPercentage;

                    rrRow++;
                }

                #endregion -- Receving Report Export --

                #region -- Purchase Order Export --

                var getPurchaseOrder = await _dbContext.FilpridePurchaseOrders
                    .Where(po => getReceivingReport.Select(item => item.POId).Contains(po.PurchaseOrderId))
                    .OrderBy(po => po.PurchaseOrderNo)
                    .ToListAsync();

                int poRow = 2;
                var currentPo = "";

                foreach (var item in getPurchaseOrder)
                {
                    if (item.PurchaseOrderNo == currentPo)
                    {
                        continue;
                    }

                    currentPo = item.PurchaseOrderNo;
                    worksheet3.Cells[poRow, 1].Value = item.Date.ToString("yyyy-MM-dd");
                    worksheet3.Cells[poRow, 2].Value = item.Terms;
                    worksheet3.Cells[poRow, 3].Value = item.Quantity;
                    worksheet3.Cells[poRow, 4].Value = await _unitOfWork.FilpridePurchaseOrder.GetPurchaseOrderCost(item.PurchaseOrderId);
                    worksheet3.Cells[poRow, 5].Value = item.Amount;
                    worksheet3.Cells[poRow, 6].Value = item.FinalPrice;
                    worksheet3.Cells[poRow, 7].Value = item.QuantityReceived;
                    worksheet3.Cells[poRow, 8].Value = item.IsReceived;
                    worksheet3.Cells[poRow, 9].Value = item.ReceivedDate != default ? item.ReceivedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff zzz") : null;
                    worksheet3.Cells[poRow, 10].Value = item.Remarks;
                    worksheet3.Cells[poRow, 11].Value = item.CreatedBy;
                    worksheet3.Cells[poRow, 12].Value = item.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                    worksheet3.Cells[poRow, 13].Value = item.IsClosed;
                    worksheet3.Cells[poRow, 14].Value = item.CancellationRemarks;
                    worksheet3.Cells[poRow, 15].Value = item.ProductId;
                    worksheet3.Cells[poRow, 16].Value = item.PurchaseOrderNo;
                    worksheet3.Cells[poRow, 17].Value = item.SupplierId;
                    worksheet3.Cells[poRow, 18].Value = item.PurchaseOrderId;
                    worksheet3.Cells[poRow, 19].Value = item.PostedBy;
                    worksheet3.Cells[poRow, 20].Value = item.PostedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet3.Cells[poRow, 21].Value = item.EditedBy;
                    worksheet3.Cells[poRow, 22].Value = item.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet3.Cells[poRow, 23].Value = item.CanceledBy;
                    worksheet3.Cells[poRow, 24].Value = item.CanceledDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet3.Cells[poRow, 25].Value = item.VoidedBy;
                    worksheet3.Cells[poRow, 26].Value = item.VoidedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet3.Cells[poRow, 27].Value = item.SupplierName;
                    worksheet3.Cells[poRow, 28].Value = item.SupplierAddress;
                    worksheet3.Cells[poRow, 29].Value = item.SupplierTin;
                    worksheet3.Cells[poRow, 30].Value = item.ProductName;
                    worksheet3.Cells[poRow, 31].Value = item.SupplierSalesOrderNo;
                    worksheet3.Cells[poRow, 32].Value = item.Status;
                    worksheet3.Cells[poRow, 33].Value = item.IsSubPo;
                    worksheet3.Cells[poRow, 34].Value = item.SubPoSeries;
                    worksheet3.Cells[poRow, 35].Value = item.CustomerId;
                    worksheet3.Cells[poRow, 36].Value = item.OldPoNo;
                    worksheet3.Cells[poRow, 37].Value = item.TriggerDate != default ? item.TriggerDate.ToString("yyyy-MM-dd") : "UNDETERMINED";
                    worksheet3.Cells[poRow, 38].Value = item.UnTriggeredQuantity;
                    worksheet3.Cells[poRow, 39].Value = item.PickUpPointId;
                    worksheet3.Cells[poRow, 40].Value = item.VatType;
                    worksheet3.Cells[poRow, 41].Value = item.TaxType;
                    worksheet3.Cells[poRow, 42].Value = item.TypeOfPurchase;

                    poRow++;
                }

                #endregion -- Purchase Order Export --

                // Convert the Excel package to a byte array
                var excelBytes = await package.GetAsByteArrayAsync();

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"JournalVoucherList_IBS_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
        }

        #endregion -- export xlsx record --

        [HttpGet]
        public IActionResult GetAllJournalVoucherIds()
        {
            var jvIds = _dbContext.FilprideJournalVoucherHeaders
                .Where(jv => jv.Type == nameof(DocumentType.Documented))
                .Select(jv => jv.JournalVoucherHeaderId)
                .ToList();

            return Json(jvIds);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ReJournalJv(int? month, int? year, CancellationToken cancellationToken)
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (!month.HasValue || !year.HasValue)
                {
                    return BadRequest("Month and year are required.");
                }

                var jvs = await _dbContext.FilprideJournalVoucherHeaders
                    .Include(x => x.Details)
                    .Where(x =>

                        x.PostedBy != null &&
                        x.Date.Month == month &&
                        x.Date.Year == year)
                    .ToListAsync(cancellationToken);

                if (!jvs.Any())
                {
                    return Json(new { sucess = true, message = "No records were returned." });
                }

                var jvReferences = jvs
                    .Select(x => x.JournalVoucherHeaderNo!)
                    .Distinct()
                    .ToList();

                var endDate = new DateOnly(year.Value, month.Value, 1).AddMonths(1);

                // Reversals of accruals are dated the next month and only month-end close creates them, so keep them.
                var existingGlEntries = await _dbContext.FilprideGeneralLedgerBooks
                    .Where(x => jvReferences.Contains(x.Reference) && x.Date < endDate)
                    .ToListAsync(cancellationToken);

                if (existingGlEntries.Count != 0)
                {
                    _dbContext.FilprideGeneralLedgerBooks.RemoveRange(existingGlEntries);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }

                foreach (var jv in jvs
                             .OrderBy(x => x.Date))
                {
                    await _unitOfWork.FilprideJournalVoucher.PostAsync(jv,
                        jv.Details!,
                        cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return Json(new { month, year, count = jvs.Count });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Json(new { success = false, error = ex.Message });
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCreateAccrual))]
        [HttpGet]
        public async Task<IActionResult> CreateAccrual(CancellationToken cancellationToken)
        {
            var viewModel = new JvCreateAccrualViewModel();

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    c.CvType == nameof(CVType.Invoicing) &&
                    c.PostedBy != null)
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.AccruedAccounts = await GetAccruedAccountsAsync(cancellationToken);

            return View(viewModel);
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCreateAccrual))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateAccrual(JvCreateAccrualViewModel viewModel, CancellationToken cancellationToken)
        {

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    c.CvType == nameof(CVType.Invoicing) &&
                    c.PostedBy != null)
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.AccruedAccounts = await GetAccruedAccountsAsync(cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information you submitted is not valid!";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var cv = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(x => x.CheckVoucherHeaderId == viewModel.CvId, cancellationToken)
                         ?? throw new NullReferenceException($"CV id {viewModel.CvId} not found");

                #region --Saving the default entries

                var generateJvNo = await _unitOfWork.FilprideJournalVoucher.GenerateCodeAsync(cv.Type, cancellationToken);
                var expenseTitle = string.Join(" ", viewModel.Details.First(d => d.Debit > 0).AccountTitle.Split(' ').Skip(1));
                var particulars = $"Accrual of '{expenseTitle}' for the month of {viewModel.TransactionDate:MMM yyyy}.";
                var model = new FilprideJournalVoucherHeader
                {
                    Type = cv.Type,
                    JournalVoucherHeaderNo = generateJvNo,
                    Date = viewModel.TransactionDate,
                    References = viewModel.References,
                    CVId = viewModel.CvId,
                    Particulars = particulars,
                    CRNo = viewModel.CrNo,
                    JVReason = viewModel.Reason,
                    CreatedBy = GetUserFullName(),
                    JvType = nameof(JvType.Accrual),
                    Payee = cv.Payee,
                    AutoReverseNextMonth = viewModel.AutoReverseNextMonth
                };

                await _dbContext.AddAsync(model, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                #endregion --Saving the default entries

                #region Details

                var jvDetails = new List<FilprideJournalVoucherDetail>();

                foreach (var acctNo in viewModel.Details)
                {
                    var accountTitle = await _unitOfWork.FilprideChartOfAccount
                                           .GetAsync(coa => coa.AccountNumber == acctNo.AccountNo, cancellationToken)
                                       ?? throw new NullReferenceException($"Account number {acctNo.AccountNo} not found");

                    var isAccrualAccount = accountTitle.AccountName.Contains("Accrued");

                    jvDetails.Add(
                        new FilprideJournalVoucherDetail
                        {
                            AccountNo = acctNo.AccountNo,
                            AccountName = accountTitle.AccountName,
                            TransactionNo = generateJvNo,
                            JournalVoucherHeaderId = model.JournalVoucherHeaderId,
                            Debit = acctNo.Debit,
                            Credit = acctNo.Credit,
                            SubAccountType = isAccrualAccount ? SubAccountType.Supplier : null,
                            SubAccountId = isAccrualAccount ? cv.SupplierId : null,
                            SubAccountName = isAccrualAccount ? cv.Payee : null,
                        }
                    );
                }

                #endregion Details

                await _dbContext.AddRangeAsync(jvDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.CreatedBy, $"Created new journal voucher# {model.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await _unitOfWork.Notifications.NotifyApproversAsync("ManagementAccountingManager", $"Journal voucher# {model.JournalVoucherHeaderNo}", cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = $"Journal voucher # {model.JournalVoucherHeaderNo} created successfully";

                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherEditAccrual))]
        [HttpGet]
        public async Task<IActionResult> EditAccrual(int id, CancellationToken cancellationToken)
        {

            try
            {
                var existingHeaderModel = await _dbContext.FilprideJournalVoucherHeaders
                    .Include(jv => jv.CheckVoucherHeader)
                    .FirstOrDefaultAsync(cvh => cvh.JournalVoucherHeaderId == id, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                var minDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

                if (await _unitOfWork.IsPeriodPostedAsync(Module.JournalVoucher, existingHeaderModel.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot edit this record because the period {existingHeaderModel.Date:MMM yyyy} is already closed.");
                }

                var existingDetailsModel = await _dbContext.FilprideJournalVoucherDetails
                    .Where(cvd => cvd.JournalVoucherHeaderId == existingHeaderModel.JournalVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                JvEditAccrualViewModel model = new()
                {
                    JvId = existingHeaderModel.JournalVoucherHeaderId,
                    TransactionDate = existingHeaderModel.Date,
                    References = existingHeaderModel.References,
                    CvId = (int)existingHeaderModel.CVId!,
                    CrNo = existingHeaderModel.CRNo,
                    Reason = existingHeaderModel.JVReason,
                    CvList = await _dbContext.FilprideCheckVoucherHeaders
                        .OrderBy(c => c.CheckVoucherHeaderNo)
                        .Where(c =>

                            c.CvType == nameof(CVType.Invoicing) &&
                            c.PostedBy != null)
                        .Select(cvh => new SelectListItem
                        {
                            Value = cvh.CheckVoucherHeaderId.ToString(),
                            Text = cvh.CheckVoucherHeaderNo
                        })
                        .ToListAsync(cancellationToken),
                    MinDate = minDate,
                    AutoReverseNextMonth = existingHeaderModel.AutoReverseNextMonth,
                    SelectedAccruedAccount = existingDetailsModel
                                                 .Where(x => x.AccountName.Contains("Accrued"))
                                                 .Select(x => x.AccountNo)
                                                 .FirstOrDefault()
                                             ?? (await GetAccruedAccountsAsync(cancellationToken)).FirstOrDefault()?.Value
                                             ?? "",
                    AccruedAccounts = await GetAccruedAccountsAsync(cancellationToken)
                };

                foreach (var detail in existingDetailsModel)
                {
                    model.Details.Add(new JvEditAccrualDetailViewModel
                    {
                        AccountNo = detail.AccountNo,
                        AccountTitle = detail.AccountName,
                        Debit = detail.Debit,
                        Credit = detail.Credit,
                    });
                }

                return View(model);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to fetch JV. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherEditAccrual))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditAccrual(JvEditAccrualViewModel viewModel, CancellationToken cancellationToken)
        {

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                        .OrderBy(c => c.CheckVoucherHeaderNo)
                        .Where(c =>

                            c.CvType == nameof(CVType.Invoicing) &&
                            c.PostedBy != null)
                        .Select(cvh => new SelectListItem
                        {
                            Value = cvh.CheckVoucherHeaderId.ToString(),
                            Text = cvh.CheckVoucherHeaderNo
                        })
                        .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.AccruedAccounts = await GetAccruedAccountsAsync(cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            try
            {
                var existingHeaderModel = await _dbContext.FilprideJournalVoucherHeaders
                    .FirstOrDefaultAsync(x => x.JournalVoucherHeaderId == viewModel.JvId, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                var cv = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(x => x.CheckVoucherHeaderId == viewModel.CvId, cancellationToken)
                         ?? throw new NullReferenceException($"CV id {viewModel.CvId} not found");

                await _dbContext.FilprideJournalVoucherDetails
                    .Where(d => d.JournalVoucherHeaderId == existingHeaderModel.JournalVoucherHeaderId)
                    .ExecuteDeleteAsync(cancellationToken);

                await _dbContext.SaveChangesAsync(cancellationToken);

                #region --Saving the default entries

                var expenseTitle = string.Join(" ", viewModel.Details.First(d => d.Debit > 0).AccountTitle.Split(' ').Skip(1));
                var particulars = $"Accrual of '{expenseTitle}' for the month of {viewModel.TransactionDate:MMM yyyy}.";
                var wasForApproval = existingHeaderModel.Status == nameof(JvStatus.ForApproval);

                existingHeaderModel.Date = viewModel.TransactionDate;
                existingHeaderModel.References = viewModel.References;
                existingHeaderModel.CVId = viewModel.CvId;
                existingHeaderModel.Particulars = particulars;
                existingHeaderModel.CRNo = viewModel.CrNo;
                existingHeaderModel.JVReason = viewModel.Reason;
                existingHeaderModel.EditedBy = GetUserFullName();
                existingHeaderModel.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();
                existingHeaderModel.Status = nameof(JvStatus.ForApproval);
                existingHeaderModel.Payee = cv.Payee;
                existingHeaderModel.AutoReverseNextMonth = viewModel.AutoReverseNextMonth;

                #endregion --Saving the default entries

                #region Details

                var jvDetails = new List<FilprideJournalVoucherDetail>();

                foreach (var acctNo in viewModel.Details)
                {
                    var accountTitle = await _unitOfWork.FilprideChartOfAccount
                                           .GetAsync(coa => coa.AccountNumber == acctNo.AccountNo, cancellationToken)
                                       ?? throw new NullReferenceException($"Account number {acctNo.AccountNo} not found");

                    var isAccrualAccount = accountTitle.AccountName.Contains("Accrued");

                    jvDetails.Add(
                        new FilprideJournalVoucherDetail
                        {
                            AccountNo = acctNo.AccountNo,
                            AccountName = accountTitle.AccountName,
                            TransactionNo = existingHeaderModel.JournalVoucherHeaderNo!,
                            JournalVoucherHeaderId = existingHeaderModel.JournalVoucherHeaderId,
                            Debit = acctNo.Debit,
                            Credit = acctNo.Credit,
                            SubAccountType = isAccrualAccount ? SubAccountType.Supplier : null,
                            SubAccountId = isAccrualAccount ? cv.SupplierId : null,
                            SubAccountName = isAccrualAccount ? cv.Payee : null,
                        }
                    );
                }

                #endregion Details

                await _dbContext.AddRangeAsync(jvDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(existingHeaderModel.EditedBy, $"Edited journal voucher# {existingHeaderModel.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);

                if (!wasForApproval)
                {
                    await _unitOfWork.Notifications.NotifyApproversAsync("ManagementAccountingManager", $"Journal voucher# {existingHeaderModel.JournalVoucherHeaderNo}", cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Journal Voucher edited successfully";
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Edited by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        private async Task ReverseAccrual(int id, CancellationToken cancellationToken)
        {
            var existingHeaderModel = await _dbContext.FilprideJournalVoucherHeaders
                .Include(x => x.Details)
                .Include(x => x.CheckVoucherHeader)
                .FirstOrDefaultAsync(x => x.JournalVoucherHeaderId == id, cancellationToken)
                ?? throw new InvalidOperationException($"Journal voucher header {id} not found.");

            var accountTitlesDto = await _unitOfWork.FilprideJournalVoucher.GetListOfAccountTitleDto(cancellationToken);
            var ledgers = new List<FilprideGeneralLedgerBook>();
            var nextMonth = existingHeaderModel.Date.AddMonths(1);
            var firstDayOfNextMonth = new DateOnly(nextMonth.Year, nextMonth.Month, 1);

            foreach (var detail in existingHeaderModel.Details!)
            {
                var account = accountTitlesDto.Find(c => c.AccountNumber == detail.AccountNo)
                    ?? throw new ArgumentException($"Account title '{detail.AccountNo}' not found.");

                var particulars = $"Reversal of accrued '{existingHeaderModel.Details.First(d => d.Debit > 0).AccountName}' for the month of {firstDayOfNextMonth:MMM yyyy}.";

                ledgers.Add(
                    new FilprideGeneralLedgerBook
                    {
                        Date = firstDayOfNextMonth,
                        Reference = existingHeaderModel.JournalVoucherHeaderNo!,
                        Description = $"Reversal of {existingHeaderModel.Particulars}",
                        AccountId = account.AccountId,
                        AccountNo = account.AccountNumber,
                        AccountTitle = account.AccountName,
                        Debit = detail.Credit,
                        Credit = detail.Debit,
                        CreatedBy = existingHeaderModel.CreatedBy!,
                        CreatedDate = existingHeaderModel.CreatedDate,
                        SubAccountType = detail.SubAccountType,
                        SubAccountId = detail.SubAccountId,
                        SubAccountName = detail.SubAccountName,
                        ModuleType = nameof(ModuleType.Journal)
                    }
                );
            }

            if (existingHeaderModel.CheckVoucherHeader?.SupplierId != null)
            {
                ledgers.SetCounterparty(
                    CounterpartyType.Supplier,
                    existingHeaderModel.CheckVoucherHeader.SupplierId,
                    existingHeaderModel.CheckVoucherHeader.SupplierName
                        ?? existingHeaderModel.CheckVoucherHeader.Payee);
            }

            if (!_unitOfWork.FilprideJournalVoucher.IsJournalEntriesBalanced(ledgers))
            {
                throw new ArgumentException("Debit and Credit is not equal, check your entries.");
            }

            await _dbContext.FilprideGeneralLedgerBooks.AddRangeAsync(ledgers, cancellationToken);
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCreateAmortization))]
        [HttpGet]
        public async Task<IActionResult> CreateAmortization(CancellationToken cancellationToken)
        {
            var viewModel = new JvCreateAmortizationViewModel();

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    c.CvType == nameof(CVType.Invoicing) &&
                    c.PostedBy != null)
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.PrepaidExpenseAccounts = await _dbContext.FilprideChartOfAccounts
                .Where(coa => coa.AccountName.Contains("Prepaid Expenses") && !coa.HasChildren)
                .Select(coa => new SelectListItem
                {
                    Value = coa.AccountNumber,
                    Text = $"{coa.AccountNumber} - {coa.AccountName}"
                })
                .ToListAsync(cancellationToken);

            return View(viewModel);
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCreateAmortization))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateAmortization(JvCreateAmortizationViewModel viewModel, CancellationToken cancellationToken)
        {

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    c.CvType == nameof(CVType.Invoicing) &&
                    c.PostedBy != null)
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.PrepaidExpenseAccounts = await _dbContext.FilprideChartOfAccounts
                .Where(coa => coa.AccountName.Contains("Prepaid Expenses") && !coa.HasChildren)
                .Select(coa => new SelectListItem
                {
                    Value = coa.AccountNumber,
                    Text = $"{coa.AccountNumber} - {coa.AccountName}"
                })
                .ToListAsync(cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information you submitted is not valid!";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var cv = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(x => x.CheckVoucherHeaderId == viewModel.CvId, cancellationToken)
                         ?? throw new NullReferenceException($"CV id {viewModel.CvId} not found");

                #region --Saving the default entries

                var generateJvNo = await _unitOfWork.FilprideJournalVoucher.GenerateCodeAsync(cv.Type, cancellationToken);
                var startingMonth = new DateOnly(viewModel.TransactionDate.Year, viewModel.TransactionDate.Month, 1);
                var endingMonth = startingMonth.AddMonths(viewModel.NumberOfMonths - 1);
                var expenseAccount = viewModel.Details.First(d => d.Debit > 0).AccountTitle;
                var prepaidAccount = viewModel.Details.First(d => d.Credit > 0).AccountTitle;
                var expenseTitle = string.Join(" ", expenseAccount.Split(' ').Skip(1));
                var particulars = $"Amortization of '{expenseTitle}' from {startingMonth:MMM yyyy} to {endingMonth:MMM yyyy}.";

                var model = new FilprideJournalVoucherHeader
                {
                    Type = cv.Type,
                    JournalVoucherHeaderNo = generateJvNo,
                    Date = viewModel.TransactionDate,
                    References = viewModel.References,
                    CVId = viewModel.CvId,
                    Particulars = particulars,
                    CRNo = viewModel.CrNo,
                    JVReason = viewModel.Reason,
                    CreatedBy = GetUserFullName(),
                    JvType = nameof(JvType.Amortization),
                    Payee = cv.Payee
                };

                await _dbContext.AddAsync(model, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                var amortizationSetting = new JvAmortizationSetting
                {
                    JvId = model.JournalVoucherHeaderId,
                    StartDate = startingMonth,
                    EndDate = endingMonth,
                    OccurrenceTotal = viewModel.NumberOfMonths,
                    OccurrenceRemaining = viewModel.NumberOfMonths - 1,
                    IsActive = true,
                    ExpenseAccount = expenseAccount,
                    PrepaidAccount = prepaidAccount,
                };

                await _dbContext.AddAsync(amortizationSetting, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                #endregion --Saving the default entries

                #region Details

                var jvDetails = new List<FilprideJournalVoucherDetail>();

                foreach (var acctNo in viewModel.Details)
                {
                    var accountTitle = await _unitOfWork.FilprideChartOfAccount
                                           .GetAsync(coa => coa.AccountNumber == acctNo.AccountNo, cancellationToken)
                                       ?? throw new NullReferenceException($"Account number {acctNo.AccountNo} not found");

                    var isPrepaidAccount = accountTitle.AccountName.Contains("Prepaid Expenses");

                    jvDetails.Add(
                        new FilprideJournalVoucherDetail
                        {
                            AccountNo = acctNo.AccountNo,
                            AccountName = accountTitle.AccountName,
                            TransactionNo = generateJvNo,
                            JournalVoucherHeaderId = model.JournalVoucherHeaderId,
                            Debit = acctNo.Debit,
                            Credit = acctNo.Credit,
                            SubAccountType = isPrepaidAccount ? SubAccountType.Supplier : null,
                            SubAccountId = isPrepaidAccount ? cv.SupplierId : null,
                            SubAccountName = isPrepaidAccount ? cv.Payee : null,
                        }
                    );
                }

                #endregion Details

                await _dbContext.AddRangeAsync(jvDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.CreatedBy, $"Created new journal voucher# {model.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await _unitOfWork.Notifications.NotifyApproversAsync("ManagementAccountingManager", $"Journal voucher# {model.JournalVoucherHeaderNo}", cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = $"Journal voucher # {model.JournalVoucherHeaderNo} created successfully";

                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherEditAmortization))]
        [HttpGet]
        public async Task<IActionResult> EditAmortization(int id, CancellationToken cancellationToken)
        {

            try
            {
                var existingAmortizationSetting = await _dbContext.JvAmortizationSettings
                    .Include(jv => jv.JvHeader)
                    .ThenInclude(jv => jv.CheckVoucherHeader)
                    .FirstOrDefaultAsync(jv => jv.JvId == id, cancellationToken);

                if (existingAmortizationSetting == null)
                {
                    TempData["info"] = "This record cannot be edited because it is automatically generated based on the amortization settings.";
                    return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
                }

                var header = existingAmortizationSetting.JvHeader;

                var minDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

                if (await _unitOfWork.IsPeriodPostedAsync(Module.JournalVoucher, header.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot edit this record because the period {header.Date:MMM yyyy} is already closed.");
                }

                var existingDetailsModel = await _dbContext.FilprideJournalVoucherDetails
                    .Where(cvd => cvd.JournalVoucherHeaderId == header.JournalVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                JvEditAmortizationViewModel model = new()
                {
                    JvId = header.JournalVoucherHeaderId,
                    TransactionDate = header.Date,
                    References = header.References,
                    CvId = (int)header.CVId!,
                    CrNo = header.CRNo,
                    Reason = header.JVReason,
                    MinDate = minDate,
                    SelectedExpenseAccount = existingAmortizationSetting.ExpenseAccount.Split(" ")[0],
                    SelectedPrepaidAccount = existingAmortizationSetting.PrepaidAccount.Split(" ")[0],
                    NumberOfMonths = existingAmortizationSetting.OccurrenceTotal,
                    Particulars = header.Particulars
                };

                model.CvList = await _dbContext.FilprideCheckVoucherHeaders
                    .OrderBy(c => c.CheckVoucherHeaderNo)
                    .Where(c =>

                        c.CvType == nameof(CVType.Invoicing) &&
                        c.PostedBy != null)
                    .Select(cvh => new SelectListItem
                    {
                        Value = cvh.CheckVoucherHeaderId.ToString(),
                        Text = cvh.CheckVoucherHeaderNo
                    })
                    .ToListAsync(cancellationToken);

                model.MinDate = await _unitOfWork
                    .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

                model.PrepaidExpenseAccounts = await _dbContext.FilprideChartOfAccounts
                    .Where(coa => coa.AccountName.Contains("Prepaid Expenses") && !coa.HasChildren)
                    .Select(coa => new SelectListItem
                    {
                        Value = coa.AccountNumber,
                        Text = $"{coa.AccountNumber} - {coa.AccountName}"
                    })
                    .ToListAsync(cancellationToken);

                foreach (var detail in existingDetailsModel)
                {
                    model.Details.Add(new JvEditAmortizationDetailViewModel
                    {
                        AccountNo = detail.AccountNo,
                        AccountTitle = detail.AccountName,
                        Debit = detail.Debit,
                        Credit = detail.Credit
                    });
                }

                return View(model);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to fetch JV. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherEditAmortization))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditAmortization(JvEditAmortizationViewModel viewModel, CancellationToken cancellationToken)
        {

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    c.CvType == nameof(CVType.Invoicing) &&
                    c.PostedBy != null)
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.PrepaidExpenseAccounts = await _dbContext.FilprideChartOfAccounts
                .Where(coa => coa.AccountName.Contains("Prepaid Expenses") && !coa.HasChildren)
                .Select(coa => new SelectListItem
                {
                    Value = coa.AccountNumber,
                    Text = $"{coa.AccountNumber} - {coa.AccountName}"
                })
                .ToListAsync(cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var existingHeaderModel = await _dbContext.FilprideJournalVoucherHeaders
                    .FirstOrDefaultAsync(x => x.JournalVoucherHeaderId == viewModel.JvId, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                var cv = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(x => x.CheckVoucherHeaderId == viewModel.CvId, cancellationToken)
                         ?? throw new NullReferenceException($"CV id {viewModel.CvId} not found");

                var amortizationSetting = await _dbContext.JvAmortizationSettings
                   .FirstOrDefaultAsync(jv => jv.JvId == existingHeaderModel.JournalVoucherHeaderId && jv.IsActive, cancellationToken)
                        ?? throw new NullReferenceException($"JV#{existingHeaderModel.JournalVoucherHeaderId} amortization settings not found.");

                await _dbContext.FilprideJournalVoucherDetails
                    .Where(d => d.JournalVoucherHeaderId == existingHeaderModel.JournalVoucherHeaderId)
                    .ExecuteDeleteAsync(cancellationToken);

                await _dbContext.SaveChangesAsync(cancellationToken);

                #region --Saving the default entries

                var startingMonth = new DateOnly(viewModel.TransactionDate.Year, viewModel.TransactionDate.Month, 1);
                var endingMonth = startingMonth.AddMonths(viewModel.NumberOfMonths - 1);
                var expenseAccount = viewModel.Details.First(d => d.Debit > 0).AccountTitle;
                var prepaidAccount = viewModel.Details.First(d => d.Credit > 0).AccountTitle;

                existingHeaderModel.Date = viewModel.TransactionDate;
                existingHeaderModel.References = viewModel.References;
                existingHeaderModel.CVId = viewModel.CvId;
                existingHeaderModel.Particulars = viewModel.Particulars;
                existingHeaderModel.CRNo = viewModel.CrNo;
                existingHeaderModel.JVReason = viewModel.Reason;
                existingHeaderModel.EditedBy = GetUserFullName();
                existingHeaderModel.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();
                existingHeaderModel.Payee = cv.Payee;

                amortizationSetting.StartDate = startingMonth;
                amortizationSetting.EndDate = endingMonth;
                amortizationSetting.OccurrenceTotal = viewModel.NumberOfMonths;
                amortizationSetting.OccurrenceRemaining = viewModel.NumberOfMonths - 1;
                amortizationSetting.IsActive = true;
                amortizationSetting.ExpenseAccount = expenseAccount;
                amortizationSetting.PrepaidAccount = prepaidAccount;

                await _dbContext.SaveChangesAsync(cancellationToken);

                #endregion --Saving the default entries

                #region Details

                var jvDetails = new List<FilprideJournalVoucherDetail>();

                foreach (var acctNo in viewModel.Details)
                {
                    var accountTitle = await _unitOfWork.FilprideChartOfAccount
                                           .GetAsync(coa => coa.AccountNumber == acctNo.AccountNo, cancellationToken)
                                       ?? throw new NullReferenceException($"Account number {acctNo.AccountNo} not found");

                    var isPrepaidAccount = accountTitle.AccountName.Contains("Prepaid Expenses");

                    jvDetails.Add(
                        new FilprideJournalVoucherDetail
                        {
                            AccountNo = acctNo.AccountNo,
                            AccountName = accountTitle.AccountName,
                            TransactionNo = existingHeaderModel.JournalVoucherHeaderNo!,
                            JournalVoucherHeaderId = existingHeaderModel.JournalVoucherHeaderId,
                            Debit = acctNo.Debit,
                            Credit = acctNo.Credit,
                            SubAccountType = isPrepaidAccount ? SubAccountType.Supplier : null,
                            SubAccountId = isPrepaidAccount ? cv.SupplierId : null,
                            SubAccountName = isPrepaidAccount ? cv.Payee : null,
                        }
                    );
                }

                #endregion Details

                await _dbContext.AddRangeAsync(jvDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(existingHeaderModel.EditedBy, $"Edited journal voucher# {existingHeaderModel.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Journal Voucher edited successfully";
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Edited by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCreateReclass))]
        [HttpGet]
        public async Task<IActionResult> CreateReclass(CancellationToken cancellationToken)
        {
            var viewModel = new JvCreateReclassViewModel();

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    (c.CvType == nameof(CVType.Invoicing) || c.CvType == nameof(CVType.Payment)) &&
                    c.PostedBy != null)
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.CoaList = await _unitOfWork.GetChartOfAccountListAsyncByNo(cancellationToken);
            viewModel.SubAccountTypeList = Enum.GetValues<SubAccountType>()
                .Select(x => new SelectListItem
                {
                    Value = x.ToString(),
                    Text = x.ToString()
                })
                .ToList();

            return View(viewModel);
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherCreateReclass))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateReclass(JvCreateReclassViewModel viewModel, CancellationToken cancellationToken)
        {

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    (c.CvType == nameof(CVType.Invoicing) || c.CvType == nameof(CVType.Payment)) &&
                    c.PostedBy != null)
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.CoaList = await _unitOfWork.GetChartOfAccountListAsyncByNo(cancellationToken);

            viewModel.SubAccountTypeList = Enum.GetValues<SubAccountType>()
                .Select(x => new SelectListItem
                {
                    Value = x.ToString(),
                    Text = x.ToString()
                })
                .ToList();

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information you submitted is not valid!";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                #region --Saving the default entries

                var generateJvNo = await _unitOfWork.FilprideJournalVoucher.GenerateCodeAsync(viewModel.Type, cancellationToken);
                var getCheckVoucherHeader = await _unitOfWork.FilprideCheckVoucher.GetAsync(x => x.CheckVoucherHeaderId == viewModel.CvId, cancellationToken: cancellationToken);

                var model = new FilprideJournalVoucherHeader
                {
                    Type = viewModel.Type,
                    JournalVoucherHeaderNo = generateJvNo,
                    Date = viewModel.TransactionDate,
                    References = viewModel.References,
                    CVId = viewModel.CvId,
                    Particulars = viewModel.Particulars,
                    CRNo = viewModel.CrNo,
                    JVReason = viewModel.Reason,
                    CreatedBy = GetUserFullName(),
                    JvType = nameof(JvType.Reclass),
                    Payee = getCheckVoucherHeader!.Payee
                };

                await _dbContext.AddAsync(model, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                #endregion --Saving the default entries

                #region Details

                var jvDetails = new List<FilprideJournalVoucherDetail>();

                foreach (var acctNo in viewModel.Details)
                {
                    var accountTitle = await _unitOfWork.FilprideChartOfAccount
                                           .GetAsync(coa => coa.AccountNumber == acctNo.AccountNo, cancellationToken)
                                       ?? throw new NullReferenceException($"Account number {acctNo.AccountNo} not found");

                    string? subAccountName = null;

                    if (acctNo.SubAccountType.HasValue && acctNo.SubAccountId.HasValue)
                    {
                        SubAccountInfoDto? subAccountInfo = await _subAccountResolver.ResolveAsync(
                            acctNo.SubAccountType.Value,
                            acctNo.SubAccountId.Value,
                            cancellationToken
                        );

                        if (subAccountInfo != null)
                        {
                            subAccountName = subAccountInfo.Name;
                        }
                    }

                    jvDetails.Add(
                        new FilprideJournalVoucherDetail
                        {
                            AccountNo = acctNo.AccountNo,
                            AccountName = accountTitle.AccountName,
                            TransactionNo = generateJvNo,
                            JournalVoucherHeaderId = model.JournalVoucherHeaderId,
                            Debit = acctNo.Debit,
                            Credit = acctNo.Credit,
                            SubAccountId = acctNo.SubAccountId,
                            SubAccountName = subAccountName,
                            SubAccountType = acctNo.SubAccountType
                        }
                    );
                }

                #endregion Details

                await _dbContext.AddRangeAsync(jvDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.CreatedBy, $"Created new journal voucher# {model.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await _unitOfWork.Notifications.NotifyApproversAsync("ManagementAccountingManager", $"Journal voucher# {model.JournalVoucherHeaderNo}", cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = $"Journal voucher # {model.JournalVoucherHeaderNo} created successfully";

                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherEditReclass))]
        [HttpGet]
        public async Task<IActionResult> EditReclass(int id, CancellationToken cancellationToken)
        {

            try
            {
                var existingHeaderModel = await _dbContext.FilprideJournalVoucherHeaders
                    .Include(jv => jv.Details)
                    .FirstOrDefaultAsync(jv => jv.JournalVoucherHeaderId == id, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                var minDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);
                if (await _unitOfWork.IsPeriodPostedAsync(Module.JournalVoucher, existingHeaderModel.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot edit this record because the period {existingHeaderModel.Date:MMM yyyy} is already closed.");
                }

                JvEditReclassViewModel model = new()
                {
                    JvId = existingHeaderModel.JournalVoucherHeaderId,
                    TransactionDate = existingHeaderModel.Date,
                    References = existingHeaderModel.References,
                    CvId = existingHeaderModel.CVId,
                    Particulars = existingHeaderModel.Particulars,
                    CrNo = existingHeaderModel.CRNo,
                    Reason = existingHeaderModel.JVReason,
                    CvList = await _dbContext.FilprideCheckVoucherHeaders
                        .OrderBy(c => c.CheckVoucherHeaderNo)
                        .Where(c =>

                            (c.CvType == nameof(CVType.Invoicing) || c.CvType == nameof(CVType.Payment)) &&
                            c.PostedBy != null)
                        .Select(cvh => new SelectListItem
                        {
                            Value = cvh.CheckVoucherHeaderId.ToString(),
                            Text = cvh.CheckVoucherHeaderNo
                        })
                        .ToListAsync(cancellationToken),
                    CoaList = await _unitOfWork.GetChartOfAccountListAsyncByNo(cancellationToken),
                    MinDate = minDate,
                    Details = existingHeaderModel.Details!
                        .Select(d => new JvEditReclassDetailViewModel
                        {
                            AccountNo = d.AccountNo,
                            AccountTitle = $"{d.AccountNo} {d.AccountName}",
                            Debit = d.Debit,
                            Credit = d.Credit,
                            SubAccountType = d.SubAccountType,
                            SubAccountId = d.SubAccountId,
                            SubAccountName = d.SubAccountName
                        })
                        .ToList(),
                    SubAccountTypeList = Enum.GetValues<SubAccountType>()
                        .Select(x => new SelectListItem
                        {
                            Value = x.ToString(),
                            Text = x.ToString()
                        })
                        .ToList()
                };

                return View(model);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to fetch jv. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
        }

        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherEditReclass))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditReclass(JvEditReclassViewModel viewModel, CancellationToken cancellationToken)
        {

            viewModel.CvList = await _dbContext.FilprideCheckVoucherHeaders
                .OrderBy(c => c.CheckVoucherHeaderNo)
                .Where(c =>

                    (c.CvType == nameof(CVType.Invoicing) || c.CvType == nameof(CVType.Payment)) &&
                    c.PostedBy != null)
                .Select(cvh => new SelectListItem
                {
                    Value = cvh.CheckVoucherHeaderId.ToString(),
                    Text = cvh.CheckVoucherHeaderNo
                })
                .ToListAsync(cancellationToken);

            viewModel.MinDate = await _unitOfWork
                .GetMinimumPeriodBasedOnThePostedPeriods(Module.JournalVoucher, cancellationToken);

            viewModel.SubAccountTypeList = Enum.GetValues<SubAccountType>()
                .Select(x => new SelectListItem
                {
                    Value = x.ToString(),
                    Text = x.ToString()
                })
                .ToList();

            viewModel.CoaList = await _unitOfWork.GetChartOfAccountListAsyncByNo(cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information you submitted is not valid!";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var existingHeaderModel = await _unitOfWork.FilprideJournalVoucher
                    .GetAsync(x => x.JournalVoucherHeaderId == viewModel.JvId, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                await _dbContext.FilprideJournalVoucherDetails
                    .Where(d => d.JournalVoucherHeaderId == existingHeaderModel.JournalVoucherHeaderId)
                    .ExecuteDeleteAsync(cancellationToken);

                await _dbContext.SaveChangesAsync(cancellationToken);

                var getCheckVoucherHeader = await _unitOfWork.FilprideCheckVoucher.GetAsync(x => x.CheckVoucherHeaderId == viewModel.CvId, cancellationToken: cancellationToken);

                #region --Saving the default entries

                existingHeaderModel.Date = viewModel.TransactionDate;
                existingHeaderModel.References = viewModel.References;
                existingHeaderModel.CVId = viewModel.CvId;
                existingHeaderModel.Particulars = viewModel.Particulars;
                existingHeaderModel.CRNo = viewModel.CrNo;
                existingHeaderModel.JVReason = viewModel.Reason;
                existingHeaderModel.EditedBy = GetUserFullName();
                existingHeaderModel.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();
                existingHeaderModel.Payee = getCheckVoucherHeader!.Payee;

                #endregion --Saving the default entries

                #region Details

                var jvDetails = new List<FilprideJournalVoucherDetail>();

                foreach (var acctNo in viewModel.Details)
                {
                    var accountTitle = await _unitOfWork.FilprideChartOfAccount
                                           .GetAsync(coa => coa.AccountNumber == acctNo.AccountNo, cancellationToken)
                                       ?? throw new NullReferenceException($"Account number {acctNo.AccountNo} not found");

                    string? subAccountName = null;

                    if (acctNo.SubAccountType.HasValue && acctNo.SubAccountId.HasValue)
                    {
                        SubAccountInfoDto? subAccountInfo = await _subAccountResolver.ResolveAsync(
                            acctNo.SubAccountType.Value,
                            acctNo.SubAccountId.Value,
                            cancellationToken
                        );

                        if (subAccountInfo != null)
                        {
                            subAccountName = subAccountInfo.Name;
                        }
                    }

                    jvDetails.Add(
                        new FilprideJournalVoucherDetail
                        {
                            AccountNo = acctNo.AccountNo,
                            AccountName = accountTitle.AccountName,
                            TransactionNo = existingHeaderModel.JournalVoucherHeaderNo!,
                            JournalVoucherHeaderId = existingHeaderModel.JournalVoucherHeaderId,
                            Debit = acctNo.Debit,
                            Credit = acctNo.Credit,
                            SubAccountId = acctNo.SubAccountId,
                            SubAccountName = subAccountName,
                            SubAccountType = acctNo.SubAccountType
                        }
                    );
                }

                #endregion Details

                await _dbContext.AddRangeAsync(jvDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(existingHeaderModel.EditedBy, $"Edited journal voucher# {existingHeaderModel.JournalVoucherHeaderNo}", "Journal Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Journal Voucher edited successfully";
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit journal vouchers. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(JournalVoucher.JournalVoucherUnpost))]
        public async Task<IActionResult> Unpost(int id, CancellationToken cancellationToken)
        {
            var jvHeader = await _unitOfWork.FilprideJournalVoucher.GetAsync(jv => jv.JournalVoucherHeaderId == id, cancellationToken);

            if (jvHeader == null)
            {
                return NotFound();
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (await _unitOfWork.IsPeriodPostedAsync(Module.JournalVoucher, jvHeader.Date, cancellationToken))
                {
                    throw new ArgumentException($"Cannot unpost this record because the period {jvHeader.Date:MMM yyyy} is already closed.");
                }

                jvHeader.PostedBy = null;
                jvHeader.PostedDate = null;
                jvHeader.Status = nameof(JvStatus.Pending);

                await _unitOfWork.FilprideCheckVoucher.RemoveRecords<FilprideGeneralLedgerBook>(gl => gl.Reference == jvHeader.JournalVoucherHeaderNo, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Unposted journal voucher# {jvHeader.JournalVoucherHeaderNo}", "Journal Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Journal Voucher has been unposted.";

                return RedirectToAction(nameof(Print), new { id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to unpost journal voucher. Error: {ErrorMessage}, Stack: {StackTrace}. Unposted by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Print), new { id });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,AccountingManager,ManagementAccountingManager")]
        public async Task<IActionResult> Approve(int id, CancellationToken cancellationToken)
        {
            var model = await _unitOfWork.FilprideJournalVoucher
                .GetAsync(cv => cv.JournalVoucherHeaderId == id, cancellationToken);

            if (model == null)
            {
                return NotFound();
            }

            if (model.Status != nameof(JvStatus.ForApproval))
            {
                TempData["error"] = "This record is not pending for approval.";
                return RedirectToAction(nameof(Print), new { id });
            }

            var isApprover =
                User.IsInRole("Admin") ||
                (User.IsInRole("AccountingManager") && model.JvType == nameof(JvType.Liquidation)) ||
                User.IsInRole("ManagementAccountingManager");

            if (!isApprover)
            {
                TempData["error"] = "You have no access to do this action.";
                return RedirectToAction(nameof(Print), new { id });
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                model.ApprovedBy = GetUserFullName();
                model.ApprovedDate = DateTimeHelper.GetCurrentPhilippineTime();
                model.Status = nameof(JvStatus.Pending);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Approved journal voucher# {model.JournalVoucherHeaderNo}", "Journal Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _unitOfWork.SaveAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Journal Voucher has been Approved.";
                return RedirectToAction(nameof(Print), new { id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to approve journal voucher. Error: {ErrorMessage}, Stack: {StackTrace}. Approved by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index), new { filterType = await GetCurrentFilterType() });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetNonTradeSupplierSelectList(CancellationToken cancellationToken = default)
        {

            var selectList = await _unitOfWork.GetFilprideNonTradeSupplierListAsyncById(cancellationToken);
            return Json(selectList);
        }

        [HttpGet]
        public async Task<IActionResult> SubAccountTypeList(string subAccountType, CancellationToken cancellationToken)
        {
            object subAccountTypeList = subAccountType switch
            {
                nameof(SubAccountType.Customer) =>
                    await _dbContext.FilprideCustomers
                        .Select(x => new SelectListItem
                        {
                            Value = x.CustomerId.ToString(),
                            Text = x.CustomerName
                        })
                        .ToListAsync(cancellationToken),

                nameof(SubAccountType.Supplier) =>
                    await _dbContext.FilprideSuppliers
                        .Select(x => new SelectListItem
                        {
                            Value = x.SupplierId.ToString(),
                            Text = x.SupplierName
                        })
                        .ToListAsync(cancellationToken),

                nameof(SubAccountType.BankAccount) =>
                    await _dbContext.FilprideBankAccounts
                        .Where(x => x.IsActive)
                        .Select(x => new SelectListItem
                        {
                            Value = x.BankAccountId.ToString(),
                            Text = x.AccountName + " - " + x.AccountNo
                        })
                        .ToListAsync(cancellationToken),

                nameof(string.Empty) =>
                    await _dbContext.Companies
                        .Select(x => new SelectListItem
                        {
                            Value = x.CompanyId.ToString(),
                            Text = x.CompanyName
                        })
                        .ToListAsync(cancellationToken),

                _ => new List<SelectListItem>()
            };

            return Json(subAccountTypeList);
        }
    }
}
