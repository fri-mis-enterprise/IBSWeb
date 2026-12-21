using System.Linq.Dynamic.Core;
using System.Security.Claims;
using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models.Enums;
using IBS.Models.Filpride.AccountsPayable;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.Integrated;
using IBS.Models.Filpride.ViewModels;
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
    public class CheckVoucherTradeController : Controller
    {
        private readonly ApplicationDbContext _dbContext;

        private readonly UserManager<ApplicationUser> _userManager;

        private readonly IUnitOfWork _unitOfWork;

        private readonly ICloudStorageService _cloudStorageService;

        private readonly ILogger<CheckVoucherTradeController> _logger;
        private readonly ISubAccountResolver _subAccountResolver;
        private readonly CheckVoucherDocumentationService _documentationService;
        private const string _apTradePayableAccountNo = "201010100";
        private const string _apNonTradePayableAccountNo = "201020200";
        private const string _commissionPayableAccountNo = "201010200";
        private const string _haulingPayableAccountNo = "201010300";
        private const string _cashInBankAccountNo = "101010100";
        private const string _advancesToSupplierAccountNo = "101060100";
        private static readonly string[] _reservedTradeAccountNumbers =
        [
            _apNonTradePayableAccountNo,
            _apTradePayableAccountNo,
            _commissionPayableAccountNo,
            _haulingPayableAccountNo,
            _cashInBankAccountNo,
            _advancesToSupplierAccountNo
        ];

        public CheckVoucherTradeController(IUnitOfWork unitOfWork,
            UserManager<ApplicationUser> userManager,
            ApplicationDbContext dbContext,
            ICloudStorageService cloudStorageService,
            ILogger<CheckVoucherTradeController> logger,
            ISubAccountResolver subAccountResolver,
            CheckVoucherDocumentationService documentationService)
        {
            _unitOfWork = unitOfWork;
            _userManager = userManager;
            _dbContext = dbContext;
            _cloudStorageService = cloudStorageService;
            _logger = logger;
            _subAccountResolver = subAccountResolver;
            _documentationService = documentationService;
        }

        private string GetUserFullName()
        {
            return User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value
                   ?? User.Identity?.Name!;
        }

        private static decimal GetAppliedAdvanceAmount(IEnumerable<FilprideCheckVoucherDetail> details)
        {
            return details
                .Where(d => d.AccountNo == _advancesToSupplierAccountNo && !d.IsDisplayEntry)
                .Sum(d => d.Credit);
        }

        private static decimal GetAccountAmount(
            string[] accountNumbers,
            string accountNumber,
            decimal[] debits,
            decimal[] credits,
            bool isDebit)
        {
            for (var i = 0; i < accountNumbers.Length; i++)
            {
                if (accountNumbers[i] == accountNumber)
                {
                    return isDebit ? debits[i] : credits[i];
                }
            }

            return 0m;
        }

        private async Task<decimal> GetAppliedAdvanceAmountAsync(int checkVoucherHeaderId, CancellationToken cancellationToken)
        {
            return await _dbContext.FilprideCheckVoucherDetails
                .Where(d => d.CheckVoucherHeaderId == checkVoucherHeaderId &&
                            d.AccountNo == _advancesToSupplierAccountNo &&
                            !d.IsDisplayEntry)
                .SumAsync(d => (decimal?)d.Credit, cancellationToken) ?? 0m;
        }

        private static List<string> ParseAdvanceReferenceNumbers(string? advancesCvNo)
        {
            return advancesCvNo?
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];
        }

        private async Task<List<FilprideCheckVoucherHeader>> GetAdvanceHeadersAsync(
            IEnumerable<string> referenceNumbers,
            int? supplierId,
            CancellationToken cancellationToken)
        {
            var references = referenceNumbers
                .Where(reference => !string.IsNullOrWhiteSpace(reference))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (references.Count == 0)
            {
                return [];
            }

            return await _dbContext.FilprideCheckVoucherHeaders
                .Where(cv =>
                    references.Contains(cv.CheckVoucherHeaderNo!) &&

                    (!supplierId.HasValue || cv.SupplierId == supplierId) &&
                    cv.IsAdvances &&
                    cv.Status == nameof(CheckVoucherPaymentStatus.Posted))
                .OrderBy(cv => cv.Date)
                .ThenBy(cv => cv.CheckVoucherHeaderNo)
                .ToListAsync(cancellationToken);
        }

        private static decimal GetAvailableAdvanceAmount(IEnumerable<FilprideCheckVoucherHeader> advanceHeaders)
        {
            return advanceHeaders.Sum(advance => Math.Max(0m, advance.CheckAmount - advance.AmountPaid));
        }

        private async Task ApplyAdvanceAmountToReferencesAsync(
            string? advancesReference,
            decimal appliedAdvanceAmount,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(advancesReference) || appliedAdvanceAmount <= 0)
            {
                return;
            }

            var references = ParseAdvanceReferenceNumbers(advancesReference);
            var advanceHeaders = await GetAdvanceHeadersAsync(references, null, cancellationToken);

            if (advanceHeaders.Count != references.Count)
            {
                throw new InvalidOperationException($"One or more advance check vouchers were not found. Reference: {advancesReference}");
            }

            var remainingAmount = appliedAdvanceAmount;
            foreach (var advance in advanceHeaders)
            {
                if (remainingAmount <= 0)
                {
                    break;
                }

                var availableAdvanceAmount = Math.Max(0m, advance.CheckAmount - advance.AmountPaid);
                if (availableAdvanceAmount <= 0)
                {
                    continue;
                }

                var amountToApply = Math.Min(availableAdvanceAmount, remainingAmount);
                advance.AmountPaid += amountToApply;
                remainingAmount -= amountToApply;
            }

            if (remainingAmount > 0)
            {
                throw new InvalidOperationException("Applied advance amount exceeds the available advance balance.");
            }
        }

        private async Task RevertAdvanceAmountFromReferencesAsync(
            string? advancesReference,
            decimal appliedAdvanceAmount,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(advancesReference) || appliedAdvanceAmount <= 0)
            {
                return;
            }

            var references = ParseAdvanceReferenceNumbers(advancesReference);
            var advanceHeaders = await GetAdvanceHeadersAsync(references, null, cancellationToken);

            if (advanceHeaders.Count != references.Count)
            {
                throw new NullReferenceException($"One or more advance check vouchers were not found. Reference: {advancesReference}");
            }

            var remainingAmount = appliedAdvanceAmount;
            foreach (var advance in advanceHeaders.OrderByDescending(cv => cv.Date).ThenByDescending(cv => cv.CheckVoucherHeaderNo))
            {
                if (remainingAmount <= 0)
                {
                    break;
                }

                if (advance.AmountPaid <= 0)
                {
                    continue;
                }

                var amountToRevert = Math.Min(advance.AmountPaid, remainingAmount);
                advance.AmountPaid = Math.Max(0m, advance.AmountPaid - amountToRevert);
                remainingAmount -= amountToRevert;
            }

            if (remainingAmount > 0)
            {
                throw new InvalidOperationException("Applied advance amount exceeds the posted advance balance.");
            }
        }

        private static decimal GetDetailAccountAmount(IEnumerable<FilprideCheckVoucherDetail> details, string accountNumber, bool isDebit)
        {
            return details
                .Where(d => !d.IsDisplayEntry && d.AccountNo == accountNumber)
                .Sum(d => isDebit ? d.Debit : d.Credit);
        }

        private static decimal RoundToFour(decimal value) => DecimalRoundingHelper.RoundToFour(value);

        private static decimal ComputeNetAfterWithholding(decimal grossAmount, bool isVatable, bool isTaxable, decimal taxPercent)
        {
            if (!isTaxable)
            {
                return grossAmount;
            }

            var netOfVatAmount = isVatable
                ? DecimalRoundingHelper.ComputeNetOfVat(grossAmount)
                : grossAmount;

            var ewtAmount = DecimalRoundingHelper.ComputeEwtAmount(netOfVatAmount, taxPercent);
            return DecimalRoundingHelper.ComputeNetOfEwt(grossAmount, ewtAmount);
        }

        private static decimal GetNetOfEwtAmount(FilprideReceivingReport receivingReport)
        {
            return ComputeNetAfterWithholding(
                receivingReport.Amount,
                receivingReport.PurchaseOrder?.VatType == SD.VatType_Vatable,
                receivingReport.PurchaseOrder?.TaxType == SD.TaxType_WithTax,
                receivingReport.TaxPercentage);
        }

        private static decimal GetCommissionNetOfEwtAmount(FilprideDeliveryReceipt deliveryReceipt)
        {
            return ComputeNetAfterWithholding(
                deliveryReceipt.CommissionAmount,
                deliveryReceipt.CustomerOrderSlip?.CommissioneeVatType == SD.VatType_Vatable,
                deliveryReceipt.CustomerOrderSlip?.CommissioneeTaxType == SD.TaxType_WithTax,
                deliveryReceipt.Commissionee?.WithholdingTaxPercent ?? 0m);
        }

        private static decimal GetFreightNetOfEwtAmount(FilprideDeliveryReceipt deliveryReceipt)
        {
            return ComputeNetAfterWithholding(
                deliveryReceipt.FreightAmount,
                deliveryReceipt.HaulerVatType == SD.VatType_Vatable,
                deliveryReceipt.HaulerTaxType == SD.TaxType_WithTax,
                deliveryReceipt.Hauler?.WithholdingTaxPercent ?? 0m);
        }

        private string GenerateFileNameToSave(string incomingFileName)
        {
            var fileName = Path.GetFileNameWithoutExtension(incomingFileName);
            var extension = Path.GetExtension(incomingFileName);
            return $"{fileName}-{DateTimeHelper.GetCurrentPhilippineTime():yyyyMMddHHmmss}{extension}";
        }

        private async Task<List<SelectListItem>> GetTradeAccountingEntryOptionsAsync(CancellationToken cancellationToken)
        {
            return (await _unitOfWork.FilprideChartOfAccount
                    .GetAllAsync(coa => !_reservedTradeAccountNumbers.Any(excludedNumber => coa.AccountNumber!.Contains(excludedNumber)) && !coa.HasChildren, cancellationToken))
                .Select(s => new SelectListItem
                {
                    Value = s.AccountNumber,
                    Text = s.AccountNumber + " " + s.AccountName
                })
                .ToList();
        }

        public IActionResult Index(string? view)
        {
            if (view == nameof(DynamicView.CheckVoucher))
            {
                return View("ExportIndex");
            }

            return View();
        }

        [HttpPost]
        public async Task<IActionResult> GetCheckVouchers([FromForm] DataTablesParameters parameters, DateOnly filterDate, CancellationToken cancellationToken)
        {
            try
            {

                var checkVoucherHeaders = _unitOfWork.FilprideCheckVoucher
                    .GetAllQuery(cv => cv.Category == "Trade");

                var totalRecords = await checkVoucherHeaders.CountAsync(cancellationToken);

                // Search filter
                if (!string.IsNullOrEmpty(parameters.Search.Value))
                {
                    var searchValue = parameters.Search.Value.ToLower();
                    var hasDate = DateOnly.TryParse(searchValue, out var date);

                    checkVoucherHeaders = checkVoucherHeaders
                        .Where(s =>
                            s.CheckVoucherHeaderNo!.ToLower().Contains(searchValue) ||
                            (hasDate && s.Date == date) ||
                            s.Supplier!.SupplierName.ToLower().Contains(searchValue) == true ||
                            s.Total.ToString().Contains(searchValue) ||
                            s.CheckAmount.ToString().Contains(searchValue) ||
                            s.Amount!.Any(a => a.ToString().Contains(searchValue)) ||
                            s.Category.ToLower().Contains(searchValue) ||
                            s.CvType!.ToLower().Contains(searchValue) == true ||
                            s.CreatedBy!.ToLower().Contains(searchValue) ||
                            s.Particulars!.ToLower().Contains(searchValue) == true ||
                            s.CheckNo!.ToLower().Contains(searchValue) == true
                        );
                }
                if (filterDate != DateOnly.MinValue && filterDate != default)
                {
                    checkVoucherHeaders = checkVoucherHeaders.Where(s => s.Date == filterDate);
                }

                // Sorting
                if (parameters.Order?.Count > 0)
                {
                    var orderColumn = parameters.Order[0];
                    var columnName = parameters.Columns[orderColumn.Column].Data;
                    var sortDirection = orderColumn.Dir.ToLower() == "asc" ? "ascending" : "descending";

                    checkVoucherHeaders = checkVoucherHeaders
                        .OrderBy($"{columnName} {sortDirection}");
                }

                var totalFilteredRecords = await checkVoucherHeaders.CountAsync(cancellationToken);

                var pagedData = await checkVoucherHeaders
                    .Skip(parameters.Start)
                    .Take(parameters.Length)
                    .Select(x => new
                    {
                        x.CheckVoucherHeaderId,
                        x.CheckVoucherHeaderNo,
                        x.Date,
                        x.SupplierName,
                        x.CheckNo,
                        x.Total,
                        x.CheckAmount,
                        x.Status,
                        x.CreatedBy,
                        x.PostedBy,
                        x.VoidedBy,
                        x.CanceledBy,
                        x.CvType,
                        x.AmountPaid,
                        DocumentType = string.IsNullOrWhiteSpace(x.DocumentedByCompanyName)
                            ? x.Type
                            : x.Type + " - " + x.DocumentedByCompanyName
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
                _logger.LogError(ex, "Failed to get check vouchers. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeCreate))]
        [HttpGet]
        public async Task<IActionResult> Create(CancellationToken cancellationToken)
        {

            CheckVoucherTradeViewModel model = new()
            {
                Suppliers = await _unitOfWork.GetFilprideTradeSupplierListAsyncById(cancellationToken),
                BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken),
                COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken),
                MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken)
            };

            await _documentationService.PrepareAsync(model.Documentation, model.Type, null, cancellationToken);

            return View(model);
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeCreate))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(CheckVoucherTradeViewModel viewModel, IFormFile? file, CancellationToken cancellationToken)
        {

            viewModel.Suppliers = await _unitOfWork.GetFilprideTradeSupplierListAsyncById(cancellationToken);
            viewModel.BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken);
            viewModel.PONo = (await _unitOfWork.FilpridePurchaseOrder
                    .GetAllAsync(
                        po => po.SupplierId == viewModel.SupplierId &&
                              po.PostedBy != null, cancellationToken))
                .Select(po => new SelectListItem
                {
                    Value = po.PurchaseOrderNo!.ToString(),
                    Text = po.PurchaseOrderNo
                })
                .ToList();
            viewModel.MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);
            string? documentationError = await _documentationService.ValidateAndNormalizeAsync(
                viewModel.Type,
                viewModel.Documentation,
                null,
                cancellationToken);
            if (documentationError != null)
            {
                ModelState.AddModelError(string.Empty, documentationError);
            }
            await _documentationService.PrepareAsync(viewModel.Documentation, viewModel.Type, null, cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                #region --Check if duplicate record

                if (!viewModel.CheckNo.Contains("DM"))
                {
                    var cv = await _unitOfWork.FilprideCheckVoucher
                        .GetAllAsync(cv =>
                            cv.CanceledBy == null &&
                            cv.VoidedBy == null &&

                            cv.CheckNo == viewModel.CheckNo &&
                            cv.BankId == viewModel.BankId, cancellationToken);

                    if (cv.Any())
                    {
                        viewModel.COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken);

                        viewModel.Suppliers = (await _unitOfWork.FilprideSupplier
                                .GetAllAsync(supp => supp.Category == "Trade", cancellationToken))
                            .Select(sup => new SelectListItem
                            {
                                Value = sup.SupplierId.ToString(),
                                Text = sup.SupplierName
                            })
                            .ToList();

                        viewModel.PONo = (await _unitOfWork.FilpridePurchaseOrder
                                .GetAllAsync(po => po.SupplierId == viewModel.SupplierId && po.PostedBy != null, cancellationToken))
                            .Select(po => new SelectListItem
                            {
                                Value = po.PurchaseOrderNo!.ToString(),
                                Text = po.PurchaseOrderNo
                            })
                            .ToList();

                        viewModel.BankAccounts = (await _unitOfWork.FilprideBankAccount
                                .GetAllAsync(b => b.IsActive, cancellationToken))
                            .Select(ba => new SelectListItem
                            {
                                Value = ba.BankAccountId.ToString(),
                                Text = ba.AccountNo + " " + ba.AccountName
                            })
                            .ToList();

                        TempData["info"] = "Check No. already exists";
                        return View(viewModel);
                    }
                }

                #endregion --Check if duplicate record

                #region -- Get PO --

                var getPurchaseOrder = await _unitOfWork.FilpridePurchaseOrder
                    .GetAsync(po => viewModel.POSeries!.Contains(po.PurchaseOrderNo), cancellationToken);

                if (getPurchaseOrder == null)
                {
                    return NotFound();
                }

                #endregion -- Get PO --

                var rrTotalAmount = viewModel.RRs?.Sum(rr => rr.Amount) ?? 0m;
                var appliedAdvanceAmount = Math.Max(0m, viewModel.AppliedAdvanceAmount);

                if (appliedAdvanceAmount > rrTotalAmount)
                {
                    ModelState.AddModelError(nameof(viewModel.AppliedAdvanceAmount), "Applied advance amount cannot exceed the total selected RR amount.");
                    TempData["warning"] = "The information provided was invalid.";
                    return View(viewModel);
                }

                if (!string.IsNullOrWhiteSpace(viewModel.AdvancesCVNo) && appliedAdvanceAmount > 0)
                {
                    var advanceReferences = ParseAdvanceReferenceNumbers(viewModel.AdvancesCVNo);
                    var advanceHeaders = await GetAdvanceHeadersAsync(advanceReferences, viewModel.SupplierId, cancellationToken);

                    if (advanceHeaders.Count != advanceReferences.Count)
                    {
                        ModelState.AddModelError(nameof(viewModel.AdvancesCVNo), "One or more selected advances vouchers were not found or are no longer available.");
                        TempData["warning"] = "The information provided was invalid.";
                        return View(viewModel);
                    }

                    var availableAdvanceAmount = GetAvailableAdvanceAmount(advanceHeaders);
                    if (appliedAdvanceAmount > availableAdvanceAmount)
                    {
                        ModelState.AddModelError(nameof(viewModel.AppliedAdvanceAmount), "Applied advance amount cannot exceed available advances.");
                        TempData["warning"] = "The information provided was invalid.";
                        return View(viewModel);
                    }
                }
                else
                {
                    viewModel.AdvancesCVNo = null;
                    appliedAdvanceAmount = 0m;
                }

                #region --Saving the default entries

                var generateCvNo = await _unitOfWork.FilprideCheckVoucher.GenerateCodeAsync(viewModel.Type!, cancellationToken);
                var cashInBank = GetAccountAmount(viewModel.AccountNumber, _cashInBankAccountNo,viewModel.Debit,viewModel.Credit, isDebit: false);

                #region -- Get Supplier

                var supplier = await _unitOfWork.FilprideSupplier
                    .GetAsync(po => po.SupplierId == viewModel.SupplierId, cancellationToken);

                if (supplier == null)
                {
                    return NotFound();
                }

                #endregion -- Get Supplier

                #region -- Get bank account

                var bank = await _unitOfWork.FilprideBankAccount
                    .GetAsync(b => b.BankAccountId == viewModel.BankId, cancellationToken);

                if (bank == null)
                {
                    return NotFound();
                }

                #endregion -- Get bank account

                var cvh = new FilprideCheckVoucherHeader
                {
                    Type = viewModel.Type!,
                    CheckVoucherHeaderNo = generateCvNo,
                    Date = viewModel.TransactionDate,
                    PONo = viewModel.POSeries,
                    SupplierId = viewModel.SupplierId,
                    SupplierName = supplier.SupplierName,
                    Particulars = viewModel.Particulars,
                    Reference = appliedAdvanceAmount > 0 ? viewModel.AdvancesCVNo : null,
                    BankId = viewModel.BankId,
                    BankAccountName = bank.AccountName,
                    BankAccountNumber = bank.AccountNo,
                    CheckNo = viewModel.CheckNo,
                    Category = "Trade",
                    Payee = viewModel.Payee,
                    CheckDate = viewModel.CheckDate,
                    CheckAmount = cashInBank,
                    Total = cashInBank,
                    CreatedBy = GetUserFullName(),
                    CvType = nameof(CVType.Supplier),
                    Address = supplier.SupplierAddress,
                    Tin = supplier.SupplierTin,
                    OldCvNo = viewModel.OldCVNo,
                    VatType = supplier.VatType,
                    TaxType = supplier.TaxType
                };

                CheckVoucherDocumentationService.Apply(cvh, viewModel.Documentation);

                await _unitOfWork.FilprideCheckVoucher.AddAsync(cvh, cancellationToken);

                #endregion --Saving the default entries

                #region --CV Details Entry

                var cvDetails = new List<FilprideCheckVoucherDetail>();
                var accountNames = (await _unitOfWork.FilprideCheckVoucher.GetListOfAccountTitleDto(cancellationToken))
                    .ToDictionary(a => a.AccountNumber, a => a.AccountName);
                for (var i = 0; i < viewModel.AccountNumber.Length; i++)
                {
                    var debitAmount = viewModel.Debit[i];
                    var creditAmount = viewModel.Credit[i];
                    if (viewModel.AccountNumber[i] == _apTradePayableAccountNo)
                    {
                        debitAmount = rrTotalAmount;
                        creditAmount = 0;
                    }
                    else if (viewModel.AccountNumber[i] == _cashInBankAccountNo)
                    {
                        debitAmount = 0;
                        creditAmount = cashInBank;
                    }
                    else if (viewModel.AccountNumber[i] == _advancesToSupplierAccountNo)
                    {
                        debitAmount = 0;
                        creditAmount = appliedAdvanceAmount;
                    }

                    if (debitAmount == 0 && creditAmount == 0)
                    {
                        continue;
                    }

                    SubAccountType? subAccountType = null;
                    int? subAccountId = null;
                    string? subAccountName = null;

                    if (viewModel.AccountNumber[i] == _cashInBankAccountNo)
                    {
                        subAccountType = SubAccountType.BankAccount;
                        subAccountId = viewModel.BankId!;
                        subAccountName = $"{bank.AccountNo} {bank.AccountName}";
                    }
                    else if (
                        viewModel.AccountNumber[i] == _apTradePayableAccountNo ||
                        viewModel.AccountNumber[i] == _advancesToSupplierAccountNo)
                    {
                        subAccountType = SubAccountType.Supplier;
                        subAccountId = viewModel.SupplierId;
                        subAccountName = supplier.SupplierName;
                    }

                    cvDetails.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = viewModel.AccountNumber[i],
                            AccountName = accountNames.GetValueOrDefault(viewModel.AccountNumber[i]) ?? throw new ArgumentException($"Account title '{viewModel.AccountNumber[i]}' not found."),
                            Debit = debitAmount,
                            Credit = creditAmount,
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            SubAccountType = subAccountType,
                            SubAccountId = subAccountId,
                            SubAccountName = subAccountName,
                        });
                }

                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(cvDetails, cancellationToken);

                #endregion --CV Details Entry

                #region -- Partial payment of RR's

                var rrAllocations = (viewModel.RRs ?? []).ToDictionary(item => item.Id, item => item.Amount);
                var selectedReports = await _dbContext.FilprideReceivingReports
                    .Include(rr => rr.PurchaseOrder)
                    .Where(rr => rrAllocations.Keys.Contains(rr.ReceivingReportId))
                    .ToDictionaryAsync(rr => rr.ReceivingReportId, cancellationToken);
                if (selectedReports.Count != rrAllocations.Count || selectedReports.Values.Any(rr =>
                        rr.PurchaseOrder == null || rr.PurchaseOrder.SupplierId != viewModel.SupplierId))
                {
                    throw new ArgumentException("A selected RR or its purchase order is missing or belongs to another supplier.");
                }

                var displayAmounts = TradeVoucherDisplayCalculator.Calculate(rrAllocations.Select(allocation =>
                {
                    var rr = selectedReports[allocation.Key];
                    if (allocation.Value > GetNetOfEwtAmount(rr) - rr.AmountPaid)
                    {
                        throw new ArgumentException($"Payment allocation exceeds the remaining balance of RR '{rr.ReceivingReportNo}'.");
                    }
                    return (rr.Amount, rr.PurchaseOrder!.VatType == SD.VatType_Vatable,
                        rr.PurchaseOrder.TaxType == SD.TaxType_WithTax, rr.TaxPercentage, allocation.Value);
                }));

                var cvTradePaymentModel = new List<FilprideCVTradePayment>();
                foreach (var item in viewModel.RRs ?? [])
                {
                    var getReceivingReport = selectedReports[item.Id];
                    if (getReceivingReport != null)
                    {
                        getReceivingReport.AmountPaid += item.Amount;
                        cvh.TaxPercent = getReceivingReport.TaxPercentage;

                        cvTradePaymentModel.Add(
                        new FilprideCVTradePayment
                        {
                            DocumentId = getReceivingReport.ReceivingReportId,
                            DocumentType = "RR",
                            CheckVoucherId = cvh.CheckVoucherHeaderId,
                            AmountPaid = item.Amount
                        });
                    }
                }

                await _dbContext.AddRangeAsync(cvTradePaymentModel, cancellationToken);

                #endregion -- Partial payment of RR's

                #region -- Additional journal entry in details

                var manualDisplayEntries = cvDetails
                    .Where(d => !d.IsDisplayEntry &&
                                d.AccountNo != _apTradePayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo &&
                                d.AccountNo != _advancesToSupplierAccountNo)
                    .Select(d => new FilprideCheckVoucherDetail
                    {
                        AccountNo = d.AccountNo,
                        AccountName = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit,
                        TransactionNo = cvh.CheckVoucherHeaderNo,
                        CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                        SubAccountType = d.SubAccountType,
                        SubAccountId = d.SubAccountId,
                        SubAccountName = d.SubAccountName,
                        IsDisplayEntry = true
                    })
                    .ToList();

                var apTradeDetail = cvDetails.FirstOrDefault(x => !x.IsDisplayEntry && x.AccountNo == _apTradePayableAccountNo);

                if (apTradeDetail != null)
                {
                    var displayAppliedAdvanceAmount = Math.Max(0m, appliedAdvanceAmount);
                    var baseAmount = displayAmounts.BaseAmount;
                    var inputVat = displayAmounts.InputVat;

                    cvDetails.Add(
                    new FilprideCheckVoucherDetail
                    {
                        AccountNo = apTradeDetail.AccountNo,
                        AccountName = apTradeDetail.AccountName,
                        Debit = baseAmount,
                        Credit = 0.00m,
                        TransactionNo = cvh.CheckVoucherHeaderNo,
                        CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                        SubAccountType = SubAccountType.Supplier,
                        SubAccountId = viewModel.SupplierId,
                        SubAccountName = supplier.SupplierName,
                        IsDisplayEntry = true
                    });

                    if (inputVat != 0)
                    {
                        cvDetails.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = "101060200",
                            AccountName = "Vat - Input",
                            Debit = inputVat,
                            Credit = 0.00m,
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            IsDisplayEntry = true
                        });
                    }

                    foreach (var withholding in displayAmounts.WithholdingByAccount)
                    {
                        var withholdingTaxAccountNo = withholding.Key;
                        var getWithholdingTaxTitle = await _dbContext.FilprideChartOfAccounts
                            .FirstOrDefaultAsync(x => x.AccountNumber == withholdingTaxAccountNo, cancellationToken)
                            ?? throw new ArgumentException($"Account title '{withholdingTaxAccountNo}' not found.");
                        cvDetails.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = getWithholdingTaxTitle.AccountNumber!,
                            AccountName = getWithholdingTaxTitle.AccountName,
                            Debit = 0.00m,
                            Credit = withholding.Value,
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            IsDisplayEntry = true
                        });
                    }

                    var displayCashInBankAmount = RoundToFour(cashInBank);

                    cvDetails.Add(
                    new FilprideCheckVoucherDetail
                    {
                        AccountNo = "101010100",
                        AccountName = "Cash in Bank",
                        Debit = 0.00m,
                        Credit = displayCashInBankAmount,
                        TransactionNo = cvh.CheckVoucherHeaderNo,
                        CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                        SubAccountType = SubAccountType.BankAccount,
                        SubAccountId = viewModel.BankId,
                        SubAccountName = $"{bank.AccountNo} {bank.AccountName}",
                        IsDisplayEntry = true
                    });

                    if (displayAppliedAdvanceAmount > 0)
                    {
                        cvDetails.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = _advancesToSupplierAccountNo,
                            AccountName = "Advances to Supplier",
                            Debit = 0.00m,
                            Credit = displayAppliedAdvanceAmount,
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            SubAccountType = SubAccountType.Supplier,
                            SubAccountId = viewModel.SupplierId,
                            SubAccountName = supplier.SupplierName,
                            IsDisplayEntry = true
                        });
                    }

                }

                cvDetails.AddRange(manualDisplayEntries);
                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(cvDetails, cancellationToken);

                #endregion -- Additional journal entry in details

                #region -- Uploading file --

                if (file != null && file.Length > 0)
                {
                    cvh.SupportingFileSavedFileName = GenerateFileNameToSave(file.FileName);
                    cvh.SupportingFileSavedUrl = await _cloudStorageService.UploadFileAsync(file, cvh.SupportingFileSavedFileName!);
                }

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(cvh.CreatedBy!, $"Created new check voucher# {cvh.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                TempData["success"] = $"Check voucher trade #{cvh.CheckVoucherHeaderNo} created successfully";
                await transaction.CommitAsync(cancellationToken);
                return RedirectToAction(nameof(Index));

                #endregion -- Uploading file --
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create check voucher. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        public async Task<IActionResult> GetPOs(int supplierId)
        {

            var purchaseOrders = await _dbContext.FilpridePurchaseOrders
                .Include(x => x.ReceivingReports)
                .Where(po => po.SupplierId == supplierId
                             && po.PostedBy != null
                             && po.QuantityReceived > 0
                             && po.ReceivingReports != null
                             && po.ReceivingReports.Any(x => !x.IsPaid))
                .ToListAsync();

            if (!purchaseOrders.Any())
            {
                return Json(null);
            }

            var poList = purchaseOrders.Where(p => !p.IsSubPo)
                .OrderBy(po => po.PurchaseOrderNo)
                .Select(po => new { Id = po.PurchaseOrderId, PONumber = po.PurchaseOrderNo })
                .ToList();
            return Json(poList);
        }

        public async Task<IActionResult> GetRRs(string[] poNumber, int? cvId, CancellationToken cancellationToken)
        {

            var query = _dbContext.FilprideReceivingReports
                .Where(rr => !rr.IsPaid
                    && poNumber.Contains(rr.PONo)
                    && rr.PostedBy != null);

            var rrAmountPaidById = new Dictionary<int, decimal>();
            var rrIds = new List<int>();

            if (cvId != null)
            {
                rrIds = await _dbContext.FilprideCVTradePayments
                    .Where(cvp => cvp.CheckVoucherId == cvId && cvp.DocumentType == "RR")
                    .Select(cvp => cvp.DocumentId)
                    .ToListAsync(cancellationToken);

                rrAmountPaidById = await _dbContext.FilprideCVTradePayments
                    .Where(cvp => cvp.CheckVoucherId == cvId && cvp.DocumentType == "RR")
                    .GroupBy(cvp => cvp.DocumentId)
                    .ToDictionaryAsync(g => g.Key, g => g.Sum(x => x.AmountPaid), cancellationToken);

                query = query.Union(_dbContext.FilprideReceivingReports
                    .Where(rr => poNumber.Contains(rr.PONo) && rrIds.Contains(rr.ReceivingReportId)));
            }

            var receivingReports = await query
                .Include(rr => rr.PurchaseOrder)
                .ThenInclude(rr => rr!.Supplier)
                .OrderBy(rr => rr.PurchaseOrder!.PurchaseOrderNo)
                .ToListAsync(cancellationToken);

            receivingReports = receivingReports
                .Where(rr => rrIds.Contains(rr.ReceivingReportId) || rr.AmountPaid < GetNetOfEwtAmount(rr))
                .ToList();

            if (!receivingReports.Any())
            {
                return Json(null);
            }

            var rrList = receivingReports
                .Select(rr =>
                {
                    var netOfVatAmount = rr.PurchaseOrder?.VatType == SD.VatType_Vatable
                        ? _unitOfWork.FilprideReceivingReport.ComputeNetOfVat(rr.Amount)
                        : rr.Amount;

                    var ewtAmount = rr.PurchaseOrder?.TaxType == SD.TaxType_WithTax
                        ? _unitOfWork.FilprideReceivingReport.ComputeEwtAmount(netOfVatAmount, rr.TaxPercentage)
                        : 0.0000m;

                    var netOfEwtAmount = rr.PurchaseOrder?.TaxType == SD.TaxType_WithTax
                        ? _unitOfWork.FilprideReceivingReport.ComputeNetOfEwt(rr.Amount, ewtAmount)
                        : rr.Amount;

                    var currentCvPaid = rrAmountPaidById.GetValueOrDefault(rr.ReceivingReportId);
                    return new
                    {
                        Id = rr.ReceivingReportId,
                        rr.ReceivingReportNo,
                        rr.PurchaseOrder?.PurchaseOrderNo,
                        rr.OldRRNo,
                        AmountPaid = rr.AmountPaid.ToString(SD.Four_Decimal_Format),
                        Balance = ((netOfEwtAmount - rr.AmountPaid) + currentCvPaid).ToString(SD.Four_Decimal_Format),
                        NetOfEwtAmount = netOfEwtAmount.ToString(SD.Four_Decimal_Format),
                    };
                }).ToList();

            return Json(rrList);
        }

        public async Task<IActionResult> GetSupplierDetails(int? supplierId)
        {

            if (supplierId == null)
            {
                return Json(null);
            }

            var supplier = await _unitOfWork.FilprideSupplier
                .GetAsync(s => s.SupplierId == supplierId);

            if (supplier == null)
            {
                return Json(null);
            }

            return Json(new
            {
                Name = supplier.SupplierName,
                Address = supplier.SupplierAddress,
                TinNo = supplier.SupplierTin,
                supplier.TaxType,
                supplier.Category,
                TaxPercent = supplier.WithholdingTaxPercent,
                supplier.VatType,
                DefaultExpense = supplier.DefaultExpenseNumber,
                WithholdingTax = supplier.WithholdingTaxTitle
            });
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeEdit))]
        [HttpGet]
        public async Task<IActionResult> Edit(int? id, CancellationToken cancellationToken)
        {
            if (id == null)
            {
                return NotFound();
            }

            try
            {

                var existingHeaderModel = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(cvh => cvh.CheckVoucherHeaderId == id, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                var minDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);
                if (await _unitOfWork.IsPeriodPostedAsync(Module.CheckVoucher, existingHeaderModel.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot edit this record because the period {existingHeaderModel.Date:MMM yyyy} is already closed.");
                }

                CheckVoucherTradeViewModel model = new()
                {
                    SupplierId = existingHeaderModel.SupplierId ?? 0,
                    Payee = existingHeaderModel.Payee!,
                    SupplierAddress = existingHeaderModel.Address,
                    SupplierTinNo = existingHeaderModel.Tin,
                    POSeries = existingHeaderModel.PONo,
                    TransactionDate = existingHeaderModel.Date,
                    BankId = existingHeaderModel.BankId,
                    CheckNo = existingHeaderModel.CheckNo!,
                    CheckDate = existingHeaderModel.CheckDate ?? DateOnly.MinValue,
                    Particulars = existingHeaderModel.Particulars!,
                    CVId = existingHeaderModel.CheckVoucherHeaderId,
                    CVNo = existingHeaderModel.CheckVoucherHeaderNo,
                    RRs = new List<ReceivingReportList>(),
                    OldCVNo = existingHeaderModel.OldCvNo,
                    Type = existingHeaderModel.Type,
                    Documentation = CheckVoucherDocumentationService.FromHeader(existingHeaderModel),
                    AdvancesCVNo = existingHeaderModel.Reference,
                    AppliedAdvanceAmount = await GetAppliedAdvanceAmountAsync(existingHeaderModel.CheckVoucherHeaderId, cancellationToken),
                    Suppliers = await _unitOfWork.GetFilprideTradeSupplierListAsyncById(cancellationToken),
                    COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken),
                    MinDate = minDate
                };

                await _documentationService.PrepareAsync(
                    model.Documentation,
                    existingHeaderModel.Type,
                    existingHeaderModel.DocumentedByCompanyName,
                    cancellationToken);

                var existingDetails = await _dbContext.FilprideCheckVoucherDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                model.DefaultPayableAmount = GetDetailAccountAmount(existingDetails, _apTradePayableAccountNo, isDebit: true);
                model.CashInBankAmount = GetDetailAccountAmount(existingDetails, _cashInBankAccountNo, isDebit: false);

                model.AdditionalAccountingEntries = existingDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId &&
                                !d.IsDisplayEntry &&
                                d.AccountNo != _apTradePayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo &&
                                d.AccountNo != _advancesToSupplierAccountNo)
                    .Select(d => new CheckVoucherTradeAccountingEntryViewModel
                    {
                        AccountNumber = d.AccountNo,
                        AccountTitle = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit
                    })
                    .ToList();

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == id && cv.DocumentType == "RR")
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    model.RRs.Add(new ReceivingReportList
                    {
                        Id = item.DocumentId,
                        Amount = item.AmountPaid
                    });
                }

                model.PONo = _dbContext.FilpridePurchaseOrders
                    .Include(x => x.ReceivingReports)
                    .Where(po => po.PostedBy != null
                                 && po.QuantityReceived > 0
                                 && po.ReceivingReports != null
                                 && po.ReceivingReports.Any(x => !x.IsPaid))
                    .OrderBy(s => s.PurchaseOrderNo)
                    .Select(s => new SelectListItem
                    {
                        Value = s.PurchaseOrderNo,
                        Text = s.PurchaseOrderNo
                    })
                    .ToList();

                model.BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken);

                return View(model);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to fetch cv trade supplier. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                return RedirectToAction(nameof(Index));
            }
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeEdit))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(CheckVoucherTradeViewModel viewModel, IFormFile? file, CancellationToken cancellationToken)
        {

            viewModel.PONo = (await _unitOfWork.FilpridePurchaseOrder
                    .GetAllAsync(p => !p.IsSubPo, cancellationToken))
                .OrderBy(s => s.PurchaseOrderNo)
                .Select(s => new SelectListItem
                {
                    Value = s.PurchaseOrderNo,
                    Text = s.PurchaseOrderNo
                })
                .ToList();
            viewModel.BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken);
            viewModel.Suppliers = await _unitOfWork.GetFilprideTradeSupplierListAsyncById(cancellationToken);
            viewModel.COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken);
            viewModel.MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);

            var existingHeaderModel = await _unitOfWork.FilprideCheckVoucher
                .GetAsync(cv => cv.CheckVoucherHeaderId == viewModel.CVId,
                    cancellationToken);

            if (existingHeaderModel == null)
            {
                return NotFound();
            }

            viewModel.Type = existingHeaderModel.Type;
            string? documentationError = await _documentationService.ValidateAndNormalizeAsync(
                existingHeaderModel.Type,
                viewModel.Documentation,
                existingHeaderModel.DocumentedByCompanyName,
                cancellationToken);
            if (documentationError != null)
            {
                ModelState.AddModelError(string.Empty, documentationError);
            }
            await _documentationService.PrepareAsync(
                viewModel.Documentation,
                existingHeaderModel.Type,
                existingHeaderModel.DocumentedByCompanyName,
                cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                #region --Saving the default entries

                #region -- Get Supplier

                var supplier = await _unitOfWork.FilprideSupplier
                    .GetAsync(po => po.SupplierId == viewModel.SupplierId, cancellationToken);

                if (supplier == null)
                {
                    return NotFound();
                }

                #endregion -- Get Supplier

                #region -- Get bank account

                var bank = await _unitOfWork.FilprideBankAccount
                    .GetAsync(b => b.BankAccountId == viewModel.BankId, cancellationToken);

                if (bank == null)
                {
                    return NotFound();
                }

                #endregion -- Get bank account
                var rrTotalAmount = viewModel.RRs?.Sum(rr => rr.Amount) ?? 0m;
                var appliedAdvanceAmount = Math.Max(0m, viewModel.AppliedAdvanceAmount);

                if (appliedAdvanceAmount > rrTotalAmount)
                {
                    ModelState.AddModelError(nameof(viewModel.AppliedAdvanceAmount), "Applied advance amount cannot exceed the total selected RR amount.");
                    TempData["warning"] = "The information provided was invalid.";
                    return View(viewModel);
                }

                if (!string.IsNullOrWhiteSpace(viewModel.AdvancesCVNo) && appliedAdvanceAmount > 0)
                {
                    var advanceReferences = ParseAdvanceReferenceNumbers(viewModel.AdvancesCVNo);
                    var advanceHeaders = await GetAdvanceHeadersAsync(advanceReferences, viewModel.SupplierId, cancellationToken);

                    if (advanceHeaders.Count != advanceReferences.Count)
                    {
                        ModelState.AddModelError(nameof(viewModel.AdvancesCVNo), "One or more selected advances vouchers were not found or are no longer available.");
                        TempData["warning"] = "The information provided was invalid.";
                        return View(viewModel);
                    }

                    var availableAdvanceAmount = GetAvailableAdvanceAmount(advanceHeaders);
                    if (appliedAdvanceAmount > availableAdvanceAmount)
                    {
                        ModelState.AddModelError(nameof(viewModel.AppliedAdvanceAmount), "Applied advance amount cannot exceed available advances.");
                        TempData["warning"] = "The information provided was invalid.";
                        return View(viewModel);
                    }
                }
                else
                {
                    viewModel.AdvancesCVNo = null;
                    appliedAdvanceAmount = 0m;
                }

                var cashInBank = GetAccountAmount(viewModel.AccountNumber, _cashInBankAccountNo, viewModel.Debit, viewModel.Credit, isDebit: false);
                existingHeaderModel.Date = viewModel.TransactionDate;
                existingHeaderModel.PONo = viewModel.POSeries;
                existingHeaderModel.SupplierId = viewModel.SupplierId;
                existingHeaderModel.SupplierName = supplier.SupplierName;
                existingHeaderModel.Address = viewModel.SupplierAddress;
                existingHeaderModel.Tin = viewModel.SupplierTinNo;
                existingHeaderModel.Particulars = viewModel.Particulars;
                existingHeaderModel.BankId = viewModel.BankId;
                existingHeaderModel.BankAccountName = bank.AccountName;
                existingHeaderModel.BankAccountNumber = bank.AccountNo;
                existingHeaderModel.CheckNo = viewModel.CheckNo;
                existingHeaderModel.Payee = viewModel.Payee;
                existingHeaderModel.CheckDate = viewModel.CheckDate;
                existingHeaderModel.CheckAmount = cashInBank;
                existingHeaderModel.Total = cashInBank;
                existingHeaderModel.EditedBy = GetUserFullName();
                existingHeaderModel.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();
                existingHeaderModel.Reference = appliedAdvanceAmount > 0 ? viewModel.AdvancesCVNo : null;
                existingHeaderModel.OldCvNo = viewModel.OldCVNo;
                existingHeaderModel.VatType = supplier.VatType;
                existingHeaderModel.TaxType = supplier.TaxType;
                CheckVoucherDocumentationService.Apply(existingHeaderModel, viewModel.Documentation);

                #endregion --Saving the default entries

                #region --CV Details Entry

                var existingDetailsModel = await _dbContext.FilprideCheckVoucherDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                _dbContext.RemoveRange(existingDetailsModel);
                await _unitOfWork.SaveAsync(cancellationToken);

                var details = new List<FilprideCheckVoucherDetail>();
                var accountNames = (await _unitOfWork.FilprideCheckVoucher.GetListOfAccountTitleDto(cancellationToken))
                    .ToDictionary(a => a.AccountNumber, a => a.AccountName);
                for (var i = 0; i < viewModel.AccountTitle.Length; i++)
                {
                    var debitAmount = viewModel.Debit[i];
                    var creditAmount = viewModel.Credit[i];

                    if (viewModel.AccountNumber[i] == _apTradePayableAccountNo)
                    {
                        debitAmount = rrTotalAmount;
                        creditAmount = 0;
                    }
                    else if (viewModel.AccountNumber[i] == _cashInBankAccountNo)
                    {
                        debitAmount = 0;
                        creditAmount = cashInBank;
                    }
                    else if (viewModel.AccountNumber[i] == _advancesToSupplierAccountNo)
                    {
                        debitAmount = 0;
                        creditAmount = appliedAdvanceAmount;
                    }

                    if (debitAmount == 0 && creditAmount == 0)
                    {
                        continue;
                    }

                    SubAccountType? subAccountType = null;
                    int? subAccountId = null;
                    string? subAccountName = null;

                    if (viewModel.AccountNumber[i] == _cashInBankAccountNo)
                    {
                        subAccountType = SubAccountType.BankAccount;
                        subAccountId = viewModel.BankId!;
                        subAccountName = $"{bank.AccountNo} {bank.AccountName}";
                    }
                    else if (
                        viewModel.AccountNumber[i] == _apTradePayableAccountNo ||
                        viewModel.AccountNumber[i] == _advancesToSupplierAccountNo)
                    {
                        subAccountType = SubAccountType.Supplier;
                        subAccountId = viewModel.SupplierId;
                        subAccountName = supplier.SupplierName;
                    }

                    details.Add(new FilprideCheckVoucherDetail
                    {
                        AccountNo = viewModel.AccountNumber[i],
                        AccountName = accountNames.GetValueOrDefault(viewModel.AccountNumber[i]) ?? throw new ArgumentException($"Account title '{viewModel.AccountNumber[i]}' not found."),
                        Debit = debitAmount,
                        Credit = creditAmount,
                        TransactionNo = existingHeaderModel.CheckVoucherHeaderNo!,
                        CheckVoucherHeaderId = viewModel.CVId,
                        SubAccountType = subAccountType,
                        SubAccountId = subAccountId,
                        SubAccountName = subAccountName,
                    });
                }

                #endregion --CV Details Entry

                #region -- Partial payment of RR's

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == existingHeaderModel.CheckVoucherHeaderId && cv.DocumentType == "RR")
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    var receivingReport = await _unitOfWork.FilprideReceivingReport
                        .GetAsync(rr => rr.ReceivingReportId == item.DocumentId, cancellationToken);

                    if (receivingReport == null)
                    {
                        return NotFound();
                    }

                    receivingReport.AmountPaid -= item.AmountPaid;
                }

                _dbContext.RemoveRange(getCheckVoucherTradePayment);
                await _unitOfWork.SaveAsync(cancellationToken);

                var rrAllocations = (viewModel.RRs ?? []).ToDictionary(item => item.Id, item => item.Amount);
                var selectedReports = await _dbContext.FilprideReceivingReports
                    .Include(rr => rr.PurchaseOrder)
                    .Where(rr => rrAllocations.Keys.Contains(rr.ReceivingReportId))
                    .ToDictionaryAsync(rr => rr.ReceivingReportId, cancellationToken);
                if (selectedReports.Count != rrAllocations.Count || selectedReports.Values.Any(rr =>
                        rr.PurchaseOrder == null || rr.PurchaseOrder.SupplierId != viewModel.SupplierId))
                {
                    throw new ArgumentException("A selected RR or its purchase order is missing or belongs to another supplier.");
                }

                var displayAmounts = TradeVoucherDisplayCalculator.Calculate(rrAllocations.Select(allocation =>
                {
                    var rr = selectedReports[allocation.Key];
                    if (allocation.Value > GetNetOfEwtAmount(rr) - rr.AmountPaid)
                    {
                        throw new ArgumentException($"Payment allocation exceeds the remaining balance of RR '{rr.ReceivingReportNo}'.");
                    }
                    return (rr.Amount, rr.PurchaseOrder!.VatType == SD.VatType_Vatable,
                        rr.PurchaseOrder.TaxType == SD.TaxType_WithTax, rr.TaxPercentage, allocation.Value);
                }));

                var cvTradePaymentModel = new List<FilprideCVTradePayment>();
                foreach (var item in viewModel.RRs ?? [])
                {
                    var getReceivingReport = selectedReports[item.Id];

                    if (getReceivingReport == null)
                    {
                        return NotFound();
                    }

                    getReceivingReport.AmountPaid += item.Amount;
                    existingHeaderModel.TaxPercent = getReceivingReport.TaxPercentage;

                    cvTradePaymentModel.Add(
                        new FilprideCVTradePayment
                        {
                            DocumentId = getReceivingReport.ReceivingReportId,
                            DocumentType = "RR",
                            CheckVoucherId = existingHeaderModel.CheckVoucherHeaderId,
                            AmountPaid = item.Amount
                        });
                }

                await _dbContext.AddRangeAsync(cvTradePaymentModel, cancellationToken);
                await _unitOfWork.SaveAsync(cancellationToken);

                #endregion -- Partial payment of RR's

                #region -- Additional details entry

                var manualDisplayEntries = details
                    .Where(d => !d.IsDisplayEntry &&
                                d.AccountNo != _apTradePayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo &&
                                d.AccountNo != _advancesToSupplierAccountNo)
                    .Select(d => new FilprideCheckVoucherDetail
                    {
                        AccountNo = d.AccountNo,
                        AccountName = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit,
                        TransactionNo = existingHeaderModel.CheckVoucherHeaderNo!,
                        CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                        SubAccountType = d.SubAccountType,
                        SubAccountId = d.SubAccountId,
                        SubAccountName = d.SubAccountName,
                        IsDisplayEntry = true
                    })
                    .ToList();

                var apTradeDetail = details.FirstOrDefault(x => !x.IsDisplayEntry && x.AccountNo == _apTradePayableAccountNo);

                if (apTradeDetail != null)
                {
                    var displayAppliedAdvanceAmount = Math.Max(0m, appliedAdvanceAmount);
                    var baseAmount = displayAmounts.BaseAmount;
                    var inputVat = displayAmounts.InputVat;

                    if (existingHeaderModel.CheckVoucherHeaderNo != null)
                    {
                        details.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = apTradeDetail.AccountNo,
                            AccountName = apTradeDetail.AccountName,
                            Debit = baseAmount,
                            Credit = 0.00m,
                            TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                            SubAccountType = SubAccountType.Supplier,
                            SubAccountId = viewModel.SupplierId,
                            SubAccountName = supplier.SupplierName,
                            IsDisplayEntry = true
                        });

                        if (inputVat != 0)
                        {
                            details.Add(
                            new FilprideCheckVoucherDetail
                            {
                                AccountNo = "101060200",
                                AccountName = "Vat - Input",
                                Debit = inputVat,
                                Credit = 0.00m,
                                TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                                CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                                IsDisplayEntry = true
                            });
                        }

                        foreach (var withholding in displayAmounts.WithholdingByAccount)
                        {
                            var withholdingTaxAccountNo = withholding.Key;
                            var getWithholdingTaxTitle = await _dbContext.FilprideChartOfAccounts
                                .FirstOrDefaultAsync(x => x.AccountNumber == withholdingTaxAccountNo, cancellationToken)
                                ?? throw new ArgumentException($"Account title '{withholdingTaxAccountNo}' not found.");
                            details.Add(
                            new FilprideCheckVoucherDetail
                            {
                                AccountNo = getWithholdingTaxTitle.AccountNumber!,
                                AccountName = getWithholdingTaxTitle.AccountName,
                                Debit = 0.00m,
                                Credit = withholding.Value,
                                TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                                CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                                IsDisplayEntry = true
                            });
                        }

                        var displayCashInBankAmount = RoundToFour(cashInBank);

                        details.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = "101010100",
                            AccountName = "Cash in Bank",
                            Debit = 0.00m,
                            Credit = displayCashInBankAmount,
                            TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                            SubAccountType = SubAccountType.BankAccount,
                            SubAccountId = viewModel.BankId,
                            SubAccountName = $"{bank.AccountNo} {bank.AccountName}",
                            IsDisplayEntry = true
                        });

                        if (displayAppliedAdvanceAmount > 0)
                        {
                            details.Add(
                            new FilprideCheckVoucherDetail
                            {
                                AccountNo = _advancesToSupplierAccountNo,
                                AccountName = "Advances to Supplier",
                                Debit = 0.00m,
                                Credit = displayAppliedAdvanceAmount,
                                TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                                CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                                SubAccountType = SubAccountType.Supplier,
                                SubAccountId = viewModel.SupplierId,
                                SubAccountName = supplier.SupplierName,
                                IsDisplayEntry = true
                            });
                        }
                    }
                    else
                    {
                        throw new Exception("Check voucher header no. not found!");
                    }

                }

                details.AddRange(manualDisplayEntries);
                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(details, cancellationToken);

                #endregion -- Additional details entry

                #region -- Uploading file --

                if (file != null && file.Length > 0)
                {
                    existingHeaderModel.SupportingFileSavedFileName = GenerateFileNameToSave(file.FileName);
                    existingHeaderModel.SupportingFileSavedUrl = await _cloudStorageService.UploadFileAsync(file, existingHeaderModel.SupportingFileSavedFileName!);
                }

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(existingHeaderModel.EditedBy!, $"Edited check voucher# {existingHeaderModel.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Trade edited successfully";
                return RedirectToAction(nameof(Index));

                #endregion -- Uploading file --
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit check voucher. Error: {ErrorMessage}, Stack: {StackTrace}. Edited by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));

                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradePreview))]
        [HttpGet]
        public async Task<IActionResult> Print(int? id, int? supplierId, CancellationToken cancellationToken)
        {
            if (id == null)
            {
                return NotFound();
            }

            var header = await _unitOfWork.FilprideCheckVoucher
                .GetAsync(cvh => cvh.CheckVoucherHeaderId == id.Value, cancellationToken);

            if (header == null)
            {
                return NotFound();
            }

            var details = await _dbContext.FilprideCheckVoucherDetails
                .Where(cvd => cvd.CheckVoucherHeaderId == header.CheckVoucherHeaderId)
                .ToListAsync(cancellationToken);

            var getSupplier = await _unitOfWork.FilprideSupplier
                .GetAsync(s => s.SupplierId == supplierId, cancellationToken);

            if (header.CvType == nameof(CVType.Supplier))
            {
                var listOfRrIds = await _dbContext.FilprideCVTradePayments
                    .Where(x => x.CheckVoucherId == header.CheckVoucherHeaderId)
                    .Select(x => x.DocumentId)
                    .Distinct()
                    .ToListAsync(cancellationToken);

                var rrList = await _unitOfWork.FilprideReceivingReport
                    .GetAllAsync(x => listOfRrIds.Contains(x.ReceivingReportId), cancellationToken);

                var siArray = rrList
                    .Where(r => !string.IsNullOrWhiteSpace(r.SupplierInvoiceNumber))
                    .OrderBy(r => r.SupplierInvoiceNumber)
                    .Select(r => r.SupplierInvoiceNumber!.Trim())
                    .Distinct()
                    .ToArray();

                ViewBag.SINoArray = siArray;
            }
            else
            {
                ViewBag.SINoArray = header.SINo?
                                        .Where(s => !string.IsNullOrWhiteSpace(s))
                                        .Select(s => s.Trim())
                                        .Distinct()
                                        .ToArray()
                                    ?? Array.Empty<string>();
            }

            var viewModel = new CheckVoucherVM
            {
                Header = header,
                Details = details,
                Supplier = getSupplier
            };

            #region --Audit Trail Recording

            FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Preview check voucher# {header.CheckVoucherHeaderNo}", "Check Voucher");
            await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

            #endregion --Audit Trail Recording

            return View(viewModel);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradePreview))]
        public async Task<IActionResult> Printed(int id, int? supplierId, CancellationToken cancellationToken)
        {
            var cv = await _unitOfWork.FilprideCheckVoucher
                .GetAsync(x => x.CheckVoucherHeaderId == id, cancellationToken);

            if (cv == null)
            {
                return NotFound();
            }

            if (!cv.IsPrinted)
            {
                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Printed original copy of check voucher# {cv.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                cv.IsPrinted = true;
                await _unitOfWork.SaveAsync(cancellationToken);
            }
            else
            {
                #region --Audit Trail Recording

                FilprideAuditTrail auditTrail = new(GetUserFullName(), $"Printed re-printed copy of check voucher# {cv.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrail, cancellationToken);

                #endregion --Audit Trail Recording
            }

            return RedirectToAction(nameof(Print), new { id, supplierId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradePost))]
        public async Task<IActionResult> Post(int id, int? supplierId, CancellationToken cancellationToken)
        {
            var modelHeader = await _unitOfWork.FilprideCheckVoucher.GetAsync(cv => cv.CheckVoucherHeaderId == id, cancellationToken);

            if (modelHeader == null)
            {
                return NotFound();
            }

            if (modelHeader.PostedBy != null)
            {
                TempData["info"] = "Check Voucher has already been posted.";
                return RedirectToAction(nameof(Print), new { id });
            }

            var modelDetails = await _dbContext.FilprideCheckVoucherDetails
                .Where(cvd => cvd.CheckVoucherHeaderId == modelHeader.CheckVoucherHeaderId && !cvd.IsDisplayEntry)
                .ToListAsync(cancellationToken);

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (await _unitOfWork.IsPeriodPostedAsync(Module.CheckVoucher, modelHeader.Date, cancellationToken))
                {
                    TempData["error"] = $"Cannot post this record because the period {modelHeader.Date:MMM yyyy} is already closed.";
                    return RedirectToAction(nameof(Print), new { id });
                }

                modelHeader.PostedBy = GetUserFullName();
                modelHeader.PostedDate = DateTimeHelper.GetCurrentPhilippineTime();
                modelHeader.Status = nameof(Status.Posted);

                #region -- Mark as paid the RR's or DR's

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == id)
                    .Include(cv => cv.CV)
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    if (item.DocumentType == "RR")
                    {
                        var receivingReport = await _unitOfWork.FilprideReceivingReport
                            .GetAsync(rr => rr.ReceivingReportId == item.DocumentId, cancellationToken);

                        var netAmount = ComputeNetAfterWithholding(
                            receivingReport!.Amount,
                            receivingReport.PurchaseOrder?.VatType == SD.VatType_Vatable,
                            receivingReport.PurchaseOrder?.TaxType == SD.TaxType_WithTax,
                            receivingReport.TaxPercentage);

                        if (receivingReport.AmountPaid >= netAmount)
                        {
                            receivingReport.IsPaid = true;
                            receivingReport.PaidDate = DateTimeHelper.GetCurrentPhilippineTime();
                        }
                    }

                    if (item.DocumentType == "DR")
                    {
                        var deliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                            .GetAsync(dr => dr.DeliveryReceiptId == item.DocumentId, cancellationToken);

                        if (item.CV.CvType == nameof(CVType.Commission))
                        {
                            var netAmount = ComputeNetAfterWithholding(
                                deliveryReceipt!.CommissionAmount,
                                deliveryReceipt.CustomerOrderSlip?.CommissioneeVatType == SD.VatType_Vatable,
                                item.CV.TaxType == SD.TaxType_WithTax,
                                item.CV.TaxPercent);

                            if (deliveryReceipt.CommissionAmountPaid >= netAmount)
                            {
                                deliveryReceipt.IsCommissionPaid = true;
                            }
                        }

                        if (item.CV.CvType == nameof(CVType.Hauler))
                        {
                            var netAmount = ComputeNetAfterWithholding(
                                deliveryReceipt!.FreightAmount,
                                deliveryReceipt.HaulerVatType == SD.VatType_Vatable,
                                item.CV.TaxType == SD.TaxType_WithTax,
                                item.CV.TaxPercent);

                            if (deliveryReceipt.FreightAmountPaid >= netAmount)
                            {
                                deliveryReceipt.IsFreightPaid = true;
                            }
                        }
                    }
                }

                #endregion -- Mark as paid the RR's or DR's

                #region Add amount paid for the advances if applicable

                var appliedAdvanceAmount = GetAppliedAdvanceAmount(modelDetails);
                await ApplyAdvanceAmountToReferencesAsync(modelHeader.Reference, appliedAdvanceAmount, cancellationToken);

                #endregion Add amount paid for the advances if applicable

                await _unitOfWork.FilprideCheckVoucher.PostAsync(modelHeader, modelDetails, cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(modelHeader.PostedBy!, $"Posted check voucher# {modelHeader.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Check Voucher has been Posted.";
                return RedirectToAction(nameof(Print), new { id, supplierId });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to post check voucher. Error: {ErrorMessage}, Stack: {StackTrace}. Posted by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);

                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeCancel))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id, string? cancellationRemarks, CancellationToken cancellationToken)
        {
            var model = await _unitOfWork.FilprideCheckVoucher
                .GetAsync(cv => cv.CheckVoucherHeaderId == id, cancellationToken);

            if (model == null)
            {
                return NotFound();
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                model.CanceledBy = GetUserFullName();
                model.CanceledDate = DateTimeHelper.GetCurrentPhilippineTime();
                model.Status = nameof(Status.Canceled);
                model.CancellationRemarks = cancellationRemarks;

                #region -- Recalculate payment of RR's or DR's

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == id)
                    .Include(cv => cv.CV)
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    if (item.DocumentType == "RR")
                    {
                        var receivingReport = await _unitOfWork.FilprideReceivingReport
                            .GetAsync(rr => rr.ReceivingReportId == item.DocumentId, cancellationToken);

                        receivingReport!.IsPaid = false;
                        receivingReport.AmountPaid -= item.AmountPaid;
                    }
                    if (item.DocumentType == "DR")
                    {
                        var deliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                            .GetAsync(dr => dr.DeliveryReceiptId == item.DocumentId, cancellationToken);

                        if (item.CV.CvType == nameof(CVType.Commission))
                        {
                            deliveryReceipt!.IsCommissionPaid = false;
                            deliveryReceipt.CommissionAmountPaid -= item.AmountPaid;
                        }
                        if (item.CV.CvType == nameof(CVType.Hauler))
                        {
                            deliveryReceipt!.IsFreightPaid = false;
                            deliveryReceipt.FreightAmountPaid -= item.AmountPaid;
                        }
                    }
                }

                #endregion -- Recalculate payment of RR's or DR's

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.CanceledBy!, $"Canceled check voucher# {model.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);

                return Json(new { success = true, message = $"Check Voucher #{model.CheckVoucherHeaderNo} has been cancelled successfully." });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Failed to cancel check voucher. Error: {ErrorMessage}, Stack: {StackTrace}. Canceled by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Void(int id, CancellationToken cancellationToken)
        {
            var model = await _unitOfWork.FilprideCheckVoucher.GetAsync(cv => cv.CheckVoucherHeaderId == id, cancellationToken);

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
                model.Status = nameof(Status.Voided);

                await _unitOfWork.GeneralLedger.ReverseEntries(model.CheckVoucherHeaderNo, cancellationToken);

                #region -- Recalculate payment of RR's or DR's

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == id)
                    .Include(cv => cv.CV)
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    if (item.DocumentType == "RR")
                    {
                        var receivingReport = await _unitOfWork.FilprideReceivingReport
                            .GetAsync(rr => rr.ReceivingReportId == item.DocumentId, cancellationToken);

                        receivingReport!.IsPaid = false;
                        receivingReport.AmountPaid -= item.AmountPaid;
                    }
                    if (item.DocumentType == "DR")
                    {
                        var deliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                            .GetAsync(dr => dr.DeliveryReceiptId == item.DocumentId, cancellationToken);

                        if (item.CV.CvType == nameof(CVType.Commission))
                        {
                            deliveryReceipt!.IsCommissionPaid = false;
                            deliveryReceipt.CommissionAmountPaid -= item.AmountPaid;
                        }
                        if (item.CV.CvType == nameof(CVType.Hauler))
                        {
                            deliveryReceipt!.IsFreightPaid = false;
                            deliveryReceipt.FreightAmountPaid -= item.AmountPaid;
                        }
                    }
                }

                #endregion -- Recalculate payment of RR's or DR's

                #region -- Revert the amount paid of advances

                var appliedAdvanceAmount = await GetAppliedAdvanceAmountAsync(model.CheckVoucherHeaderId, cancellationToken);
                await RevertAdvanceAmountFromReferencesAsync(model.Reference, appliedAdvanceAmount, cancellationToken);

                #endregion -- Revert the amount paid of advances

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(model.VoidedBy!, $"Voided check voucher# {model.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);

                return Json(new { success = true, message = $"Check Voucher #{model.CheckVoucherHeaderNo} has been voided successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to void check voucher. Error: {ErrorMessage}, Stack: {StackTrace}. Voided by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeUnpost))]
        public async Task<IActionResult> Unpost(int id, CancellationToken cancellationToken)
        {
            var cvHeader = await _unitOfWork.FilprideCheckVoucher.GetAsync(cv => cv.CheckVoucherHeaderId == id, cancellationToken);

            if (cvHeader == null)
            {
                return NotFound();
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (await _unitOfWork.IsPeriodPostedAsync(Module.CheckVoucher, cvHeader.Date, cancellationToken))
                {
                    TempData["error"] = $"Cannot unpost this record because the period {cvHeader.Date:MMM yyyy} is already closed.";
                    return RedirectToAction(nameof(Print), new { id });
                }

                if (cvHeader.DcrDate != null)
                {
                    TempData["error"] = "This record cannot be unposted because it already has a DCR date. Please contact Finance to resolve.";
                    return RedirectToAction(nameof(Print), new { id });
                }

                cvHeader.PostedBy = null;
                cvHeader.Status = nameof(CheckVoucherPaymentStatus.ForPosting);

                await _unitOfWork.FilprideCheckVoucher.RemoveRecords<FilprideGeneralLedgerBook>(gl => gl.Reference == cvHeader.CheckVoucherHeaderNo, cancellationToken);

                #region -- Revert the tagging of RR's or DR's

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == id)
                    .Include(cv => cv.CV)
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    if (item.DocumentType == "RR")
                    {
                        var receivingReport = await _unitOfWork.FilprideReceivingReport
                            .GetAsync(rr => rr.ReceivingReportId == item.DocumentId, cancellationToken);

                        receivingReport!.IsPaid = false;
                    }
                    if (item.DocumentType == "DR")
                    {
                        var deliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                            .GetAsync(dr => dr.DeliveryReceiptId == item.DocumentId, cancellationToken);
                        if (item.CV.CvType == nameof(CVType.Commission))
                        {
                            deliveryReceipt!.IsCommissionPaid = false;
                        }
                        if (item.CV.CvType == nameof(CVType.Hauler))
                        {
                            deliveryReceipt!.IsFreightPaid = false;
                        }
                    }
                }

                #endregion -- Revert the tagging of RR's or DR's

                #region -- Revert the amount paid of advances

                var appliedAdvanceAmount = await GetAppliedAdvanceAmountAsync(cvHeader.CheckVoucherHeaderId, cancellationToken);
                await RevertAdvanceAmountFromReferencesAsync(cvHeader.Reference, appliedAdvanceAmount, cancellationToken);

                #endregion -- Revert the amount paid of advances

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(), $"Unposted check voucher# {cvHeader.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Check Voucher has been Unposted.";
                return RedirectToAction(nameof(Print), new { id });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to unpost check voucher. Error: {ErrorMessage}, Stack: {StackTrace}. Voided by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Print), new { id });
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

            try
            {
                var recordIds = selectedRecord.Split(',').Select(int.Parse).ToList();

                // Retrieve the selected invoices from the database
                var selectedList = await _unitOfWork.FilprideCheckVoucher
                    .GetAllAsync(cvh => recordIds.Contains(cvh.CheckVoucherHeaderId) && cvh.CvType != nameof(CVType.Payment));

                // Create the Excel package
                using var package = new ExcelPackage();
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

                #region -- Receving Report Table Header --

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

                #endregion -- Receving Report Table Header --

                #region -- Check Voucher Header Table Header --

                var worksheet = package.Workbook.Worksheets.Add("CheckVoucherHeader");

                worksheet.Cells["A1"].Value = "TransactionDate";
                worksheet.Cells["B1"].Value = "ReceivingReportNo";
                worksheet.Cells["C1"].Value = "SalesInvoiceNo";
                worksheet.Cells["D1"].Value = "PurchaseOrderNo";
                worksheet.Cells["E1"].Value = "Particulars";
                worksheet.Cells["F1"].Value = "CheckNo";
                worksheet.Cells["G1"].Value = "Category";
                worksheet.Cells["H1"].Value = "Payee";
                worksheet.Cells["I1"].Value = "CheckDate";
                worksheet.Cells["J1"].Value = "StartDate";
                worksheet.Cells["K1"].Value = "EndDate";
                worksheet.Cells["L1"].Value = "NumberOfMonths";
                worksheet.Cells["M1"].Value = "NumberOfMonthsCreated";
                worksheet.Cells["N1"].Value = "LastCreatedDate";
                worksheet.Cells["O1"].Value = "AmountPerMonth";
                worksheet.Cells["P1"].Value = "IsComplete";
                worksheet.Cells["Q1"].Value = "AccruedType";
                worksheet.Cells["R1"].Value = "Reference";
                worksheet.Cells["S1"].Value = "CreatedBy";
                worksheet.Cells["T1"].Value = "CreatedDate";
                worksheet.Cells["U1"].Value = "Total";
                worksheet.Cells["V1"].Value = "Amount";
                worksheet.Cells["W1"].Value = "CheckAmount";
                worksheet.Cells["X1"].Value = "CVType";
                worksheet.Cells["Y1"].Value = "AmountPaid";
                worksheet.Cells["Z1"].Value = "IsPaid";
                worksheet.Cells["AA1"].Value = "CancellationRemarks";
                worksheet.Cells["AB1"].Value = "OriginalBankId";
                worksheet.Cells["AC1"].Value = "OriginalSeriesNumber";
                worksheet.Cells["AD1"].Value = "OriginalSupplierId";
                worksheet.Cells["AE1"].Value = "OriginalDocumentId";
                worksheet.Cells["AF1"].Value = "PostedBy";
                worksheet.Cells["AG1"].Value = "PostedDate";
                worksheet.Cells["AH1"].Value = "EditedBy";
                worksheet.Cells["AI1"].Value = "EditedDate";
                worksheet.Cells["AJ1"].Value = "CanceledBy";
                worksheet.Cells["AK1"].Value = "CanceledDate";
                worksheet.Cells["AL1"].Value = "VoidedBy";
                worksheet.Cells["AM1"].Value = "VoidedDate";
                worksheet.Cells["AN1"].Value = "OldCvNo";
                worksheet.Cells["AO1"].Value = "SupplierName";
                worksheet.Cells["AP1"].Value = "BankAccountName";
                worksheet.Cells["AQ1"].Value = "BankAccountNumber";
                worksheet.Cells["AR1"].Value = "Status";
                worksheet.Cells["AS1"].Value = "IsDocumentedByOtherCompany";
                worksheet.Cells["AT1"].Value = "DocumentedByCompanyName";
                worksheet.Cells["AU1"].Value = "SupportingFileSavedFileName";
                worksheet.Cells["AV1"].Value = "SupportingFileSavedUrl";
                worksheet.Cells["AW1"].Value = "DcpDate";
                worksheet.Cells["AX1"].Value = "DcrDate";
                worksheet.Cells["AY1"].Value = "IsAdvances";
                worksheet.Cells["AZ1"].Value = "IsEmployeeAdvance";
                worksheet.Cells["BA1"].Value = "Address";
                worksheet.Cells["BB1"].Value = "Tin";
                worksheet.Cells["BC1"].Value = "VatType";
                worksheet.Cells["BD1"].Value = "TaxType";
                worksheet.Cells["BE1"].Value = "TaxPercent";
                worksheet.Cells["BF1"].Value = "IsPayroll";
                worksheet.Cells["BG1"].Value = "LiquidationDate";
                worksheet.Cells["BH1"].Value = "ApprovedBy";
                worksheet.Cells["BI1"].Value = "ApprovedDate";

                #endregion -- Check Voucher Header Table Header --

                #region -- Check Voucher Details Table Header --

                var worksheet2 = package.Workbook.Worksheets.Add("CheckVoucherDetails");

                worksheet2.Cells["A1"].Value = "AccountNo";
                worksheet2.Cells["B1"].Value = "AccountName";
                worksheet2.Cells["C1"].Value = "TransactionNo";
                worksheet2.Cells["D1"].Value = "Debit";
                worksheet2.Cells["E1"].Value = "Credit";
                worksheet2.Cells["F1"].Value = "CVHeaderId";
                worksheet2.Cells["G1"].Value = "OriginalDocumentId";
                worksheet2.Cells["H1"].Value = "Amount";
                worksheet2.Cells["I1"].Value = "AmountPaid";
                worksheet2.Cells["J1"].Value = "SupplierId";
                worksheet2.Cells["K1"].Value = "EwtPercent";
                worksheet2.Cells["L1"].Value = "IsUserSelected";
                worksheet2.Cells["M1"].Value = "IsVatable";
                worksheet2.Cells["N1"].Value = "IsDisplayEntry";
                worksheet2.Cells["O1"].Value = "SubAccountType";
                worksheet2.Cells["P1"].Value = "SubAccountId";
                worksheet2.Cells["Q1"].Value = "SubAccountName";

                #endregion -- Check Voucher Details Table Header --

                #region -- Check Voucher Trade Payments Table Header --

                var worksheet5 = package.Workbook.Worksheets.Add("CheckVoucherTradePayments");

                worksheet5.Cells["A1"].Value = "Id";
                worksheet5.Cells["B1"].Value = "DocumentId";
                worksheet5.Cells["C1"].Value = "DocumentType";
                worksheet5.Cells["D1"].Value = "CheckVoucherId";
                worksheet5.Cells["E1"].Value = "AmountPaid";

                #endregion -- Check Voucher Trade Payments Table Header --

                #region -- Check Voucher Multiple Payment Table Header --

                var worksheet6 = package.Workbook.Worksheets.Add("MultipleCheckVoucherPayments");

                worksheet6.Cells["A1"].Value = "Id";
                worksheet6.Cells["B1"].Value = "CheckVoucherHeaderPaymentId";
                worksheet6.Cells["C1"].Value = "CheckVoucherHeaderInvoiceId";
                worksheet6.Cells["D1"].Value = "AmountPaid";

                #endregion -- Check Voucher Multiple Payment Table Header --

                #region -- Check Voucher Header Export (Trade and Invoicing)--

                int row = 2;

                foreach (var item in selectedList)
                {
                    worksheet.Cells[row, 1].Value = item.Date.ToString("yyyy-MM-dd");
                    if (item.RRNo != null && !item.RRNo.Contains(null))
                    {
                        worksheet.Cells[row, 2].Value = string.Join(", ", item.RRNo.Select(rrNo => rrNo.ToString()));
                    }
                    if (item.SINo != null && !item.SINo.Contains(null))
                    {
                        worksheet.Cells[row, 3].Value = string.Join(", ", item.SINo.Select(siNo => siNo.ToString()));
                    }
                    if (item.PONo != null && !item.PONo.Contains(null))
                    {
                        worksheet.Cells[row, 4].Value = string.Join(", ", item.PONo.Select(poNo => poNo.ToString()));
                    }

                    worksheet.Cells[row, 5].Value = item.Particulars;
                    worksheet.Cells[row, 6].Value = item.CheckNo;
                    worksheet.Cells[row, 7].Value = item.Category;
                    worksheet.Cells[row, 8].Value = item.Payee;
                    worksheet.Cells[row, 9].Value = item.CheckDate?.ToString("yyyy-MM-dd");
                    worksheet.Cells[row, 18].Value = item.Reference;
                    worksheet.Cells[row, 19].Value = item.CreatedBy;
                    worksheet.Cells[row, 20].Value = item.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                    worksheet.Cells[row, 21].Value = item.Total;
                    if (item.Amount != null)
                    {
                        worksheet.Cells[row, 22].Value = string.Join(" ", item.Amount.Select(amount => amount.ToString("N4")));
                    }
                    worksheet.Cells[row, 23].Value = item.CheckAmount;
                    worksheet.Cells[row, 24].Value = item.CvType;
                    worksheet.Cells[row, 25].Value = item.AmountPaid;
                    worksheet.Cells[row, 26].Value = item.IsPaid;
                    worksheet.Cells[row, 27].Value = item.CancellationRemarks;
                    worksheet.Cells[row, 28].Value = item.BankId;
                    worksheet.Cells[row, 29].Value = item.CheckVoucherHeaderNo;
                    worksheet.Cells[row, 30].Value = item.SupplierId;
                    worksheet.Cells[row, 31].Value = item.CheckVoucherHeaderId;
                    worksheet.Cells[row, 32].Value = item.PostedBy;
                    worksheet.Cells[row, 33].Value = item.PostedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 34].Value = item.EditedBy;
                    worksheet.Cells[row, 35].Value = item.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 36].Value = item.CanceledBy;
                    worksheet.Cells[row, 37].Value = item.CanceledDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 38].Value = item.VoidedBy;
                    worksheet.Cells[row, 39].Value = item.VoidedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 40].Value = item.OldCvNo;
                    worksheet.Cells[row, 41].Value = item.SupplierName;
                    worksheet.Cells[row, 42].Value = item.BankAccountName;
                    worksheet.Cells[row, 43].Value = item.BankAccountNumber;
                    worksheet.Cells[row, 44].Value = item.Status;
                    worksheet.Cells[row, 45].Value = item.IsDocumentedByOtherCompany;
                    worksheet.Cells[row, 46].Value = item.DocumentedByCompanyName;
                    worksheet.Cells[row, 47].Value = item.SupportingFileSavedFileName;
                    worksheet.Cells[row, 48].Value = item.SupportingFileSavedUrl;
                    worksheet.Cells[row, 49].Value = item.DcpDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet.Cells[row, 50].Value = item.DcrDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet.Cells[row, 51].Value = item.IsAdvances;
                    worksheet.Cells[row, 52].Value = item.IsEmployeeAdvance;
                    worksheet.Cells[row, 53].Value = item.Address;
                    worksheet.Cells[row, 54].Value = item.Tin;
                    worksheet.Cells[row, 55].Value = item.VatType;
                    worksheet.Cells[row, 56].Value = item.TaxType;
                    worksheet.Cells[row, 57].Value = item.TaxPercent;
                    worksheet.Cells[row, 58].Value = item.IsPayroll;
                    worksheet.Cells[row, 59].Value = item.LiquidationDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet.Cells[row, 60].Value = item.ApprovedBy;
                    worksheet.Cells[row, 61].Value = item.ApprovedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;

                    row++;
                }

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => recordIds.Contains(cv.CheckVoucherId) && cv.DocumentType == "RR")
                    .ToListAsync();

                int cvRow = 2;
                foreach (var payment in getCheckVoucherTradePayment)
                {
                    worksheet5.Cells[cvRow, 1].Value = payment.Id;
                    worksheet5.Cells[cvRow, 2].Value = payment.DocumentId;
                    worksheet5.Cells[cvRow, 3].Value = payment.DocumentType;
                    worksheet5.Cells[cvRow, 4].Value = payment.CheckVoucherId;
                    worksheet5.Cells[cvRow, 5].Value = payment.AmountPaid;

                    cvRow++;
                }

                #endregion -- Check Voucher Header Export (Trade and Invoicing)--

                #region -- Check Voucher Header Export (Payment) --

                var cvNos = selectedList.Select(item => item.CheckVoucherHeaderNo).ToList();

                var checkVoucherPayment = (await _unitOfWork.FilprideCheckVoucher
                        .GetAllAsync(cvh => cvh.Reference != null))
                    .Where(cvh => cvh.Reference != null &&
                        cvh.Reference
                            .Split(',', StringSplitOptions.TrimEntries)
                            .Any(r => cvNos.Contains(r)))
                    .ToList();

                foreach (var item in checkVoucherPayment)
                {
                    worksheet.Cells[row, 1].Value = item.Date.ToString("yyyy-MM-dd");
                    if (item.RRNo != null && !item.RRNo.Contains(null))
                    {
                        worksheet.Cells[row, 2].Value = string.Join(", ", item.RRNo.Select(rrNo => rrNo.ToString()));
                    }
                    if (item.SINo != null && !item.SINo.Contains(null))
                    {
                        worksheet.Cells[row, 3].Value = string.Join(", ", item.SINo.Select(siNo => siNo.ToString()));
                    }
                    if (item.PONo != null && !item.PONo.Contains(null))
                    {
                        worksheet.Cells[row, 4].Value = string.Join(", ", item.PONo.Select(poNo => poNo.ToString()));
                    }

                    worksheet.Cells[row, 5].Value = item.Particulars;
                    worksheet.Cells[row, 6].Value = item.CheckNo;
                    worksheet.Cells[row, 7].Value = item.Category;
                    worksheet.Cells[row, 8].Value = item.Payee;
                    worksheet.Cells[row, 9].Value = item.CheckDate?.ToString("yyyy-MM-dd");
                    worksheet.Cells[row, 18].Value = item.Reference;
                    worksheet.Cells[row, 19].Value = item.CreatedBy;
                    worksheet.Cells[row, 20].Value = item.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                    worksheet.Cells[row, 21].Value = item.Total;
                    if (item.Amount != null)
                    {
                        worksheet.Cells[row, 22].Value = string.Join(" ", item.Amount.Select(amount => amount.ToString("N4")));
                    }
                    worksheet.Cells[row, 23].Value = item.CheckAmount;
                    worksheet.Cells[row, 24].Value = item.CvType;
                    worksheet.Cells[row, 25].Value = item.AmountPaid;
                    worksheet.Cells[row, 26].Value = item.IsPaid;
                    worksheet.Cells[row, 27].Value = item.CancellationRemarks;
                    worksheet.Cells[row, 28].Value = item.BankId;
                    worksheet.Cells[row, 29].Value = item.CheckVoucherHeaderNo;
                    worksheet.Cells[row, 30].Value = item.SupplierId;
                    worksheet.Cells[row, 31].Value = item.CheckVoucherHeaderId;
                    worksheet.Cells[row, 32].Value = item.PostedBy;
                    worksheet.Cells[row, 33].Value = item.PostedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 34].Value = item.EditedBy;
                    worksheet.Cells[row, 35].Value = item.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 36].Value = item.CanceledBy;
                    worksheet.Cells[row, 37].Value = item.CanceledDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 38].Value = item.VoidedBy;
                    worksheet.Cells[row, 39].Value = item.VoidedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;
                    worksheet.Cells[row, 40].Value = item.OldCvNo;
                    worksheet.Cells[row, 41].Value = item.SupplierName;
                    worksheet.Cells[row, 42].Value = item.BankAccountName;
                    worksheet.Cells[row, 43].Value = item.BankAccountNumber;
                    worksheet.Cells[row, 44].Value = item.Status;
                    worksheet.Cells[row, 45].Value = item.IsDocumentedByOtherCompany;
                    worksheet.Cells[row, 46].Value = item.DocumentedByCompanyName;
                    worksheet.Cells[row, 47].Value = item.SupportingFileSavedFileName;
                    worksheet.Cells[row, 48].Value = item.SupportingFileSavedUrl;
                    worksheet.Cells[row, 49].Value = item.DcpDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet.Cells[row, 50].Value = item.DcrDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet.Cells[row, 51].Value = item.IsAdvances;
                    worksheet.Cells[row, 52].Value = item.IsEmployeeAdvance;
                    worksheet.Cells[row, 53].Value = item.Address;
                    worksheet.Cells[row, 54].Value = item.Tin;
                    worksheet.Cells[row, 55].Value = item.VatType;
                    worksheet.Cells[row, 56].Value = item.TaxType;
                    worksheet.Cells[row, 57].Value = item.TaxPercent;
                    worksheet.Cells[row, 58].Value = item.IsPayroll;
                    worksheet.Cells[row, 59].Value = item.LiquidationDate?.ToString("yyyy-MM-dd") ?? null;
                    worksheet.Cells[row, 60].Value = item.ApprovedBy;
                    worksheet.Cells[row, 61].Value = item.ApprovedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;

                    row++;
                }

                var cvPaymentId = checkVoucherPayment.Select(cvn => cvn.CheckVoucherHeaderId).ToList();
                var getCheckVoucherMultiplePayment = await _dbContext.FilprideMultipleCheckVoucherPayments
                    .Where(cv => cvPaymentId.Contains(cv.CheckVoucherHeaderPaymentId))
                    .ToListAsync();

                int cvn = 2;
                foreach (var payment in getCheckVoucherMultiplePayment)
                {
                    worksheet6.Cells[cvn, 1].Value = payment.Id;
                    worksheet6.Cells[cvn, 2].Value = payment.CheckVoucherHeaderPaymentId;
                    worksheet6.Cells[cvn, 3].Value = payment.CheckVoucherHeaderInvoiceId;
                    worksheet6.Cells[cvn, 4].Value = payment.AmountPaid;

                    cvn++;
                }

                #endregion -- Check Voucher Header Export (Payment) --

                #region -- Check Voucher Details Export (Trade and Invoicing) --

                var getCvDetails = await _dbContext.FilprideCheckVoucherDetails
                    .Where(cvd => cvNos.Contains(cvd.TransactionNo))
                    .OrderBy(cvd => cvd.CheckVoucherHeaderId)
                    .ToListAsync();

                var cvdRow = 2;

                foreach (var item in getCvDetails)
                {
                    worksheet2.Cells[cvdRow, 1].Value = item.AccountNo;
                    worksheet2.Cells[cvdRow, 2].Value = item.AccountName;
                    worksheet2.Cells[cvdRow, 3].Value = item.TransactionNo;
                    worksheet2.Cells[cvdRow, 4].Value = item.Debit;
                    worksheet2.Cells[cvdRow, 5].Value = item.Credit;
                    worksheet2.Cells[cvdRow, 6].Value = item.CheckVoucherHeaderId;
                    worksheet2.Cells[cvdRow, 7].Value = item.CheckVoucherDetailId;
                    worksheet2.Cells[cvdRow, 8].Value = item.Amount;
                    worksheet2.Cells[cvdRow, 9].Value = item.AmountPaid;
                    worksheet2.Cells[cvdRow, 10].Value = item.SubAccountId;
                    worksheet2.Cells[cvdRow, 11].Value = item.EwtPercent;
                    worksheet2.Cells[cvdRow, 12].Value = item.IsUserSelected;
                    worksheet2.Cells[cvdRow, 13].Value = item.IsVatable;
                    worksheet2.Cells[cvdRow, 14].Value = item.IsDisplayEntry;
                    worksheet2.Cells[cvdRow, 15].Value = item.SubAccountType?.ToString();
                    worksheet2.Cells[cvdRow, 16].Value = item.SubAccountId;
                    worksheet2.Cells[cvdRow, 17].Value = item.SubAccountName;

                    cvdRow++;
                }

                #endregion -- Check Voucher Details Export (Trade and Invoicing) --

                #region -- Check Voucher Details Export (Payment) --

                var getCvPaymentDetails = await _dbContext.FilprideCheckVoucherDetails
                    .Where(cvd => checkVoucherPayment.Select(cvh => cvh.CheckVoucherHeaderNo).Contains(cvd.TransactionNo))
                    .OrderBy(cvd => cvd.CheckVoucherHeaderId)
                    .ToListAsync();

                foreach (var item in getCvPaymentDetails)
                {
                    worksheet2.Cells[cvdRow, 1].Value = item.AccountNo;
                    worksheet2.Cells[cvdRow, 2].Value = item.AccountName;
                    worksheet2.Cells[cvdRow, 3].Value = item.TransactionNo;
                    worksheet2.Cells[cvdRow, 4].Value = item.Debit;
                    worksheet2.Cells[cvdRow, 5].Value = item.Credit;
                    worksheet2.Cells[cvdRow, 6].Value = item.CheckVoucherHeaderId;
                    worksheet2.Cells[cvdRow, 7].Value = item.CheckVoucherDetailId;
                    worksheet2.Cells[cvdRow, 8].Value = item.Amount;
                    worksheet2.Cells[cvdRow, 9].Value = item.AmountPaid;
                    worksheet2.Cells[cvdRow, 10].Value = item.SubAccountId;
                    worksheet2.Cells[cvdRow, 11].Value = item.EwtPercent;
                    worksheet2.Cells[cvdRow, 12].Value = item.IsUserSelected;
                    worksheet2.Cells[cvdRow, 13].Value = item.IsVatable;
                    worksheet2.Cells[cvdRow, 14].Value = item.IsDisplayEntry;
                    worksheet2.Cells[cvdRow, 15].Value = item.SubAccountType?.ToString();
                    worksheet2.Cells[cvdRow, 16].Value = item.SubAccountId;
                    worksheet2.Cells[cvdRow, 17].Value = item.SubAccountName;

                    cvdRow++;
                }

                #endregion -- Check Voucher Details Export (Payment) --

                #region -- Receiving Report Export --

                var selectedIds = selectedList.Select(item => item.CheckVoucherHeaderId).ToList();

                var cvTradePaymentList = await _dbContext.FilprideCVTradePayments
                    .Where(p => selectedIds.Contains(p.CheckVoucherId))
                    .ToListAsync();

                var rrIds = cvTradePaymentList.Select(item => item.DocumentId).ToList();

                var getReceivingReport = (await _unitOfWork.FilprideReceivingReport
                    .GetAllAsync(rr => rrIds.Contains(rr.ReceivingReportId))).ToList();

                var rrRow = 2;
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

                #endregion -- Receiving Report Export --

                #region -- Purchase Order Export --

                var getPurchaseOrder = (await _unitOfWork.FilpridePurchaseOrder
                        .GetAllAsync(po => getReceivingReport.Select(item => item.POId).Contains(po.PurchaseOrderId)))
                    .OrderBy(po => po.PurchaseOrderNo)
                    .ToList();

                var poRow = 2;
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
                    worksheet3.Cells[poRow, 37].Value = item.TriggerDate.ToString("yyyy-MM-dd");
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

                return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"CheckVoucherList_IBS_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to export check voucher. Exported by: {UserName}", _userManager.GetUserName(User));
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        #endregion -- export xlsx record --

        [HttpGet]
        public async Task<IActionResult> GetAllCheckVoucherIds()
        {
            var cvIds = (await _unitOfWork.FilprideCheckVoucher
                 .GetAllAsync(cv => cv.Type == nameof(DocumentType.Documented)))
                 .Select(cv => cv.CheckVoucherHeaderId)
                 .ToList();

            return Json(cvIds);
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeCreateCommissionPayment))]
        [HttpGet]
        public async Task<IActionResult> CreateCommissionPayment(CancellationToken cancellationToken)
        {

            CommissionPaymentViewModel model = new()
            {
                Suppliers = await _unitOfWork.GetFilprideCommissioneeListAsyncById(cancellationToken),
                BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken),
                COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken),
                MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken)
            };

            await _documentationService.PrepareAsync(model.Documentation, model.Type, null, cancellationToken);

            return View(model);
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeCreateCommissionPayment))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateCommissionPayment(CommissionPaymentViewModel viewModel, IFormFile? file, CancellationToken cancellationToken)
        {

            viewModel.Suppliers = await _unitOfWork.GetFilprideCommissioneeListAsyncById(cancellationToken);
            viewModel.BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken);
            viewModel.COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken);
            viewModel.MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);
            string? documentationError = await _documentationService.ValidateAndNormalizeAsync(
                viewModel.Type,
                viewModel.Documentation,
                null,
                cancellationToken);
            if (documentationError != null)
            {
                ModelState.AddModelError(string.Empty, documentationError);
            }
            await _documentationService.PrepareAsync(viewModel.Documentation, viewModel.Type, null, cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                #region --Check if duplicate record

                if (!viewModel.CheckNo.Contains("DM"))
                {
                    var cv = await _unitOfWork.FilprideCheckVoucher
                        .GetAllAsync(cv =>
                            cv.CanceledBy == null &&
                            cv.VoidedBy == null &&

                            cv.CheckNo == viewModel.CheckNo &&
                            cv.BankId == viewModel.BankId, cancellationToken);

                    if (cv.Any())
                    {
                        TempData["info"] = "Check No. Is already exist";
                        return View(viewModel);
                    }
                }

                #endregion --Check if duplicate record

                #region -- Get DR --

                var getDeliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                    .GetAsync(
                        dr => dr.DeliveryReceiptId == viewModel.DRs.Select(d => d.Id).FirstOrDefault() &&
                              true, cancellationToken);

                if (getDeliveryReceipt == null)
                {
                    return NotFound();
                }

                #endregion -- Get DR --

                #region --Saving the default entries

                var generateCvNo = await _unitOfWork.FilprideCheckVoucher
                    .GenerateCodeAsync(viewModel.Type!, cancellationToken);
                var cashInBank = GetAccountAmount(viewModel.AccountNumber, _cashInBankAccountNo, viewModel.Debit, viewModel.Credit, isDebit: false);

                #region -- Get Supplier

                var supplier = await _unitOfWork.FilprideSupplier
                    .GetAsync(po => po.SupplierId == viewModel.SupplierId, cancellationToken);

                if (supplier == null)
                {
                    return NotFound();
                }

                #endregion -- Get Supplier

                #region -- Get bank account

                var bank = await _unitOfWork.FilprideBankAccount
                    .GetAsync(b => b.BankAccountId == viewModel.BankId, cancellationToken);

                if (bank == null)
                {
                    return NotFound();
                }

                #endregion -- Get bank account

                var cvh = new FilprideCheckVoucherHeader
                {
                    CheckVoucherHeaderNo = generateCvNo,
                    Date = viewModel.TransactionDate,
                    SupplierId = viewModel.SupplierId,
                    Particulars = viewModel.Particulars,
                    SINo = [viewModel.SiNo ?? string.Empty],
                    BankId = viewModel.BankId,
                    CheckNo = viewModel.CheckNo,
                    Category = "Trade",
                    Payee = viewModel.Payee,
                    CheckDate = viewModel.CheckDate,
                    CheckAmount = cashInBank,
                    Total = cashInBank,
                    CreatedBy = GetUserFullName(),
                    Type = viewModel.Type,
                    CvType = nameof(CVType.Commission),
                    SupplierName = supplier.SupplierName,
                    Address = supplier.SupplierAddress,
                    Tin = supplier.SupplierTin,
                    BankAccountName = bank.AccountName,
                    BankAccountNumber = bank.AccountNo,
                    OldCvNo = viewModel.OldCVNo,
                    VatType = supplier.VatType,
                    TaxType = supplier.TaxType,
                    TaxPercent = supplier.WithholdingTaxPercent ?? 0m
                };

                CheckVoucherDocumentationService.Apply(cvh, viewModel.Documentation);

                await _unitOfWork.FilprideCheckVoucher.AddAsync(cvh, cancellationToken);

                #endregion --Saving the default entries

                #region --CV Details Entry

                var cvDetails = new List<FilprideCheckVoucherDetail>();
                var accountNames = (await _unitOfWork.FilprideCheckVoucher.GetListOfAccountTitleDto(cancellationToken))
                    .ToDictionary(a => a.AccountNumber, a => a.AccountName);
                for (var i = 0; i < viewModel.AccountNumber.Length; i++)
                {
                    if (viewModel.Debit[i] == 0 && viewModel.Credit[i] == 0)
                    {
                        continue;
                    }

                    SubAccountType? subAccountType;
                    int? subAccountId;
                    string? subAccountName;

                    if (viewModel.AccountTitle[i].Contains("Cash in Bank"))
                    {
                        subAccountType = SubAccountType.BankAccount;
                        subAccountId = viewModel.BankId!;
                        subAccountName = $"{bank.AccountNo} {bank.AccountName}";
                    }
                    else
                    {
                        subAccountType = SubAccountType.Supplier;
                        subAccountId = viewModel.SupplierId;
                        subAccountName = supplier.SupplierName;
                    }

                    cvDetails.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = viewModel.AccountNumber[i],
                            AccountName = accountNames.GetValueOrDefault(viewModel.AccountNumber[i]) ?? throw new ArgumentException($"Account title '{viewModel.AccountNumber[i]}' not found."),
                            Debit = viewModel.Debit[i],
                            Credit = viewModel.Credit[i],
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            SubAccountType = subAccountType,
                            SubAccountId = subAccountId,
                            SubAccountName = subAccountName,
                        });
                }

                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(cvDetails, cancellationToken);

                var drAllocations = viewModel.DRs.ToDictionary(item => item.Id, item => item.Amount);
                var selectedReports = await _dbContext.FilprideDeliveryReceipts
                    .Include(dr => dr.CustomerOrderSlip)
                    .Include(dr => dr.Commissionee)
                    .Include(dr => dr.Hauler)
                    .Where(dr => drAllocations.Keys.Contains(dr.DeliveryReceiptId))
                    .ToDictionaryAsync(dr => dr.DeliveryReceiptId, cancellationToken);
                if (selectedReports.Count != drAllocations.Count || selectedReports.Values.Any(dr =>
                        dr.CustomerOrderSlip == null || dr.Commissionee == null || dr.CommissioneeId != viewModel.SupplierId))
                {
                    throw new ArgumentException("A selected DR or its tax source is missing or belongs to another payee.");
                }

                var displayAmounts = TradeVoucherDisplayCalculator.Calculate(drAllocations.Select(allocation =>
                {
                    var dr = selectedReports[allocation.Key];
                    if (allocation.Value > GetCommissionNetOfEwtAmount(dr) - dr.CommissionAmountPaid)
                    {
                        throw new ArgumentException($"Payment allocation exceeds the remaining balance of DR '{dr.DeliveryReceiptNo}'.");
                    }
                    return (dr.CommissionAmount,
                        dr.CustomerOrderSlip!.CommissioneeVatType == SD.VatType_Vatable,
                        dr.CustomerOrderSlip.CommissioneeTaxType == SD.TaxType_WithTax,
                        dr.Commissionee!.WithholdingTaxPercent ?? 0m, allocation.Value);
                }));

                var manualDisplayEntries = cvDetails
                    .Where(d => !d.IsDisplayEntry &&
                                d.AccountNo != _commissionPayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo)
                    .Select(d => new FilprideCheckVoucherDetail
                    {
                        AccountNo = d.AccountNo,
                        AccountName = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit,
                        TransactionNo = d.TransactionNo,
                        CheckVoucherHeaderId = d.CheckVoucherHeaderId,
                        SubAccountType = d.SubAccountType,
                        SubAccountId = d.SubAccountId,
                        SubAccountName = d.SubAccountName,
                        IsDisplayEntry = true
                    })
                    .ToList();
                var commissionDetail = cvDetails.FirstOrDefault(d => !d.IsDisplayEntry && d.AccountNo == _commissionPayableAccountNo);

                if (commissionDetail != null)
                {
                    var baseAmount = displayAmounts.BaseAmount;
                    var inputVat = displayAmounts.InputVat;

                    cvDetails.Add(
                        new FilprideCheckVoucherDetail
                    {
                        AccountNo = commissionDetail.AccountNo,
                        AccountName = commissionDetail.AccountName,
                        Debit = baseAmount,
                        Credit = 0.00m,
                        TransactionNo = cvh.CheckVoucherHeaderNo,
                        CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                        SubAccountType = SubAccountType.Supplier,
                        SubAccountId = viewModel.SupplierId,
                        SubAccountName = supplier.SupplierName,
                        IsDisplayEntry = true
                    });

                    if (inputVat != 0)
                    {
                        cvDetails.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = "101060200",
                            AccountName = "Vat - Input",
                            Debit = inputVat,
                            Credit = 0.00m,
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            IsDisplayEntry = true
                        });
                    }

                    foreach (var withholding in displayAmounts.WithholdingByAccount)
                    {
                        var withholdingTaxAccountNo = withholding.Key;
                        var getWithholdingTaxTitle = await _dbContext.FilprideChartOfAccounts
                            .FirstOrDefaultAsync(x => x.AccountNumber == withholdingTaxAccountNo, cancellationToken)
                            ?? throw new ArgumentException($"Account title '{withholdingTaxAccountNo}' not found.");
                        cvDetails.Add(
                            new FilprideCheckVoucherDetail
                        {
                            AccountNo = getWithholdingTaxTitle.AccountNumber!,
                            AccountName = getWithholdingTaxTitle.AccountName,
                            Debit = 0.00m,
                            Credit = withholding.Value,
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            IsDisplayEntry = true
                        });
                    }

                    cvDetails.AddRange(manualDisplayEntries);

                    cvDetails.Add(
                        new FilprideCheckVoucherDetail
                    {
                        AccountNo = _cashInBankAccountNo,
                        AccountName = "Cash in Bank",
                        Debit = 0.00m,
                        Credit = cashInBank,
                        TransactionNo = cvh.CheckVoucherHeaderNo,
                        CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                        SubAccountType = SubAccountType.BankAccount,
                        SubAccountId = viewModel.BankId,
                        SubAccountName = $"{bank.AccountNo} {bank.AccountName}",
                        IsDisplayEntry = true
                    });
                }
                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(cvDetails, cancellationToken);

                #endregion --CV Details Entry

                #region -- Partial payment of DR's

                var cVTradePaymentModel = new List<FilprideCVTradePayment>();
                foreach (var item in viewModel.DRs)
                {
                    var getDeliveryReceipts = selectedReports[item.Id];

                    if (getDeliveryReceipts == null)
                    {
                        return NotFound();
                    }

                    getDeliveryReceipts.CommissionAmountPaid += item.Amount;

                    cVTradePaymentModel.Add(
                        new FilprideCVTradePayment
                        {
                            DocumentId = getDeliveryReceipts.DeliveryReceiptId,
                            DocumentType = "DR",
                            CheckVoucherId = cvh.CheckVoucherHeaderId,
                            AmountPaid = item.Amount
                        });
                }

                await _dbContext.AddRangeAsync(cVTradePaymentModel, cancellationToken);

                #endregion -- Partial payment of DR's

                #region -- Uploading file --

                if (file != null && file.Length > 0)
                {
                    cvh.SupportingFileSavedFileName = GenerateFileNameToSave(file.FileName);
                    cvh.SupportingFileSavedUrl = await _cloudStorageService.UploadFileAsync(file, cvh.SupportingFileSavedFileName!);
                }

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(cvh.CreatedBy!, $"Created new check voucher# {cvh.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                TempData["success"] = $"Check voucher trade #{cvh.CheckVoucherHeaderNo} created successfully";
                await transaction.CommitAsync(cancellationToken);
                return RedirectToAction(nameof(Index));

                #endregion -- Uploading file --
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create commission payment. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeCreateHaulerPayment))]
        [HttpGet]
        public async Task<IActionResult> CreateHaulerPayment(CancellationToken cancellationToken)
        {

            HaulerPaymentViewModel model = new()
            {
                Suppliers = await _unitOfWork.GetFilprideHaulerListAsyncById(cancellationToken),
                BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken),
                COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken),
                MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken)
            };

            await _documentationService.PrepareAsync(model.Documentation, model.Type, null, cancellationToken);

            return View(model);
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeCreateHaulerPayment))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateHaulerPayment(HaulerPaymentViewModel viewModel, IFormFile? file, CancellationToken cancellationToken)
        {

            viewModel.Suppliers = await _unitOfWork.GetFilprideHaulerListAsyncById(cancellationToken);
            viewModel.BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken);
            viewModel.COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken);
            viewModel.MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);
            string? documentationError = await _documentationService.ValidateAndNormalizeAsync(
                viewModel.Type,
                viewModel.Documentation,
                null,
                cancellationToken);
            if (documentationError != null)
            {
                ModelState.AddModelError(string.Empty, documentationError);
            }
            await _documentationService.PrepareAsync(viewModel.Documentation, viewModel.Type, null, cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                #region --Check if duplicate record

                if (!viewModel.CheckNo.Contains("DM"))
                {
                    var cv = await _unitOfWork.FilprideCheckVoucher
                        .GetAllAsync(cv =>
                            cv.CanceledBy == null &&
                            cv.VoidedBy == null &&

                            cv.CheckNo == viewModel.CheckNo &&
                            cv.BankId == viewModel.BankId, cancellationToken);

                    if (cv.Any())
                    {
                        TempData["info"] = "Check No. Is already exist";
                        return View(viewModel);
                    }
                }

                #endregion --Check if duplicate record

                #region -- Get DR --

                var getDeliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                    .GetAsync(dr => dr.DeliveryReceiptId == viewModel.DRs.Select(d => d.Id).FirstOrDefault()
, cancellationToken);

                if (getDeliveryReceipt == null)
                {
                    return NotFound();
                }

                #endregion -- Get DR --

                #region --Saving the default entries

                var generateCvNo = await _unitOfWork.FilprideCheckVoucher
                    .GenerateCodeAsync(viewModel.Type!, cancellationToken);
                var cashInBank = GetAccountAmount(viewModel.AccountNumber, _cashInBankAccountNo, viewModel.Debit, viewModel.Credit, isDebit: false);

                #region -- Get Supplier

                var supplier = await _unitOfWork.FilprideSupplier
                    .GetAsync(po => po.SupplierId == viewModel.SupplierId, cancellationToken);

                if (supplier == null)
                {
                    return NotFound();
                }

                #endregion -- Get Supplier

                #region -- Get bank account

                var bank = await _unitOfWork.FilprideBankAccount
                    .GetAsync(b => b.BankAccountId == viewModel.BankId, cancellationToken);

                if (bank == null)
                {
                    return NotFound();
                }

                #endregion -- Get bank account

                var cvh = new FilprideCheckVoucherHeader
                {
                    CheckVoucherHeaderNo = generateCvNo,
                    Date = viewModel.TransactionDate,
                    SupplierId = viewModel.SupplierId,
                    Total = cashInBank,
                    Particulars = viewModel.Particulars,
                    BankId = viewModel.BankId,
                    CheckNo = viewModel.CheckNo,
                    Category = "Trade",
                    Payee = viewModel.Payee,
                    CheckDate = viewModel.CheckDate,
                    CheckAmount = cashInBank,
                    CvType = nameof(CVType.Hauler),
                    CreatedBy = GetUserFullName(),
                    CreatedDate = DateTimeHelper.GetCurrentPhilippineTime(),
                    SupplierName = supplier.SupplierName,
                    Address = viewModel.SupplierAddress,
                    Tin = viewModel.SupplierTinNo,
                    Type = viewModel.Type,
                    BankAccountName = bank.AccountName,
                    BankAccountNumber = bank.AccountNo,
                    OldCvNo = viewModel.OldCVNo,
                    SINo = [viewModel.SiNo ?? string.Empty],
                    VatType = supplier.VatType,
                    TaxType = supplier.TaxType,
                    TaxPercent = supplier.WithholdingTaxPercent ?? 0m
                };

                CheckVoucherDocumentationService.Apply(cvh, viewModel.Documentation);

                await _unitOfWork.FilprideCheckVoucher.AddAsync(cvh, cancellationToken);

                #endregion --Saving the default entries

                #region --CV Details Entry

                var cvDetails = new List<FilprideCheckVoucherDetail>();
                var accountNames = (await _unitOfWork.FilprideCheckVoucher.GetListOfAccountTitleDto(cancellationToken))
                    .ToDictionary(a => a.AccountNumber, a => a.AccountName);
                for (var i = 0; i < viewModel.AccountNumber.Length; i++)
                {
                    if (viewModel.Debit[i] == 0 && viewModel.Credit[i] == 0)
                    {
                        continue;
                    }

                    SubAccountType? subAccountType;
                    int? subAccountId;
                    string? subAccountName;

                    if (viewModel.AccountTitle[i].Contains("Cash in Bank"))
                    {
                        subAccountType = SubAccountType.BankAccount;
                        subAccountId = viewModel.BankId!;
                        subAccountName = $"{bank.AccountNo} {bank.AccountName}";
                    }
                    else
                    {
                        subAccountType = SubAccountType.Supplier;
                        subAccountId = viewModel.SupplierId;
                        subAccountName = supplier.SupplierName;
                    }

                    cvDetails.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = viewModel.AccountNumber[i],
                            AccountName = accountNames.GetValueOrDefault(viewModel.AccountNumber[i]) ?? throw new ArgumentException($"Account title '{viewModel.AccountNumber[i]}' not found."),
                            Debit = viewModel.Debit[i],
                            Credit = viewModel.Credit[i],
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            SubAccountType = subAccountType,
                            SubAccountId = subAccountId,
                            SubAccountName = subAccountName,
                        });
                }

                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(cvDetails, cancellationToken);

                var drAllocations = viewModel.DRs.ToDictionary(item => item.Id, item => item.Amount);
                var selectedReports = await _dbContext.FilprideDeliveryReceipts
                    .Include(dr => dr.CustomerOrderSlip)
                    .Include(dr => dr.Commissionee)
                    .Include(dr => dr.Hauler)
                    .Where(dr => drAllocations.Keys.Contains(dr.DeliveryReceiptId))
                    .ToDictionaryAsync(dr => dr.DeliveryReceiptId, cancellationToken);
                if (selectedReports.Count != drAllocations.Count || selectedReports.Values.Any(dr =>
                        dr.Hauler == null || dr.HaulerId != viewModel.SupplierId))
                {
                    throw new ArgumentException("A selected DR or its tax source is missing or belongs to another payee.");
                }

                var displayAmounts = TradeVoucherDisplayCalculator.Calculate(drAllocations.Select(allocation =>
                {
                    var dr = selectedReports[allocation.Key];
                    if (allocation.Value > GetFreightNetOfEwtAmount(dr) - dr.FreightAmountPaid)
                    {
                        throw new ArgumentException($"Payment allocation exceeds the remaining balance of DR '{dr.DeliveryReceiptNo}'.");
                    }
                    return (dr.FreightAmount, dr.HaulerVatType == SD.VatType_Vatable,
                        dr.HaulerTaxType == SD.TaxType_WithTax, dr.Hauler!.WithholdingTaxPercent ?? 0m, allocation.Value);
                }));

                var manualDisplayEntries = cvDetails
                    .Where(d => !d.IsDisplayEntry &&
                                d.AccountNo != _haulingPayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo)
                    .Select(d => new FilprideCheckVoucherDetail
                    {
                        AccountNo = d.AccountNo,
                        AccountName = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit,
                        TransactionNo = d.TransactionNo,
                        CheckVoucherHeaderId = d.CheckVoucherHeaderId,
                        SubAccountType = d.SubAccountType,
                        SubAccountId = d.SubAccountId,
                        SubAccountName = d.SubAccountName,
                        IsDisplayEntry = true
                    })
                    .ToList();
                var haulingDetail = cvDetails.FirstOrDefault(d => !d.IsDisplayEntry && d.AccountNo == _haulingPayableAccountNo);

                if (haulingDetail != null)
                {
                    var baseAmount = displayAmounts.BaseAmount;
                    var inputVat = displayAmounts.InputVat;

                    cvDetails.Add(
                        new FilprideCheckVoucherDetail
                    {
                        AccountNo = haulingDetail.AccountNo,
                        AccountName = haulingDetail.AccountName,
                        Debit = baseAmount,
                        Credit = 0.00m,
                        TransactionNo = cvh.CheckVoucherHeaderNo,
                        CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                        SubAccountType = SubAccountType.Supplier,
                        SubAccountId = viewModel.SupplierId,
                        SubAccountName = supplier.SupplierName,
                        IsDisplayEntry = true
                    });

                    if (inputVat != 0)
                    {
                        cvDetails.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = "101060200",
                            AccountName = "Vat - Input",
                            Debit = inputVat,
                            Credit = 0.00m,
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            IsDisplayEntry = true
                        });
                    }

                    foreach (var withholding in displayAmounts.WithholdingByAccount)
                    {
                        var withholdingTaxAccountNo = withholding.Key;
                        var getWithholdingTaxTitle = await _dbContext.FilprideChartOfAccounts
                            .FirstOrDefaultAsync(x => x.AccountNumber == withholdingTaxAccountNo, cancellationToken)
                            ?? throw new ArgumentException($"Account title '{withholdingTaxAccountNo}' not found.");
                        cvDetails.Add(
                            new FilprideCheckVoucherDetail
                        {
                            AccountNo = getWithholdingTaxTitle.AccountNumber!,
                            AccountName = getWithholdingTaxTitle.AccountName,
                            Debit = 0.00m,
                            Credit = withholding.Value,
                            TransactionNo = cvh.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                            IsDisplayEntry = true
                        });
                    }

                    cvDetails.AddRange(manualDisplayEntries);

                    cvDetails.Add(
                        new FilprideCheckVoucherDetail
                    {
                        AccountNo = _cashInBankAccountNo,
                        AccountName = "Cash in Bank",
                        Debit = 0.00m,
                        Credit = cashInBank,
                        TransactionNo = cvh.CheckVoucherHeaderNo,
                        CheckVoucherHeaderId = cvh.CheckVoucherHeaderId,
                        SubAccountType = SubAccountType.BankAccount,
                        SubAccountId = viewModel.BankId,
                        SubAccountName = $"{bank.AccountNo} {bank.AccountName}",
                        IsDisplayEntry = true
                    });
                }
                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(cvDetails, cancellationToken);

                #endregion --CV Details Entry

                #region -- Partial payment of DR's

                var cVTradePaymentModel = new List<FilprideCVTradePayment>();
                foreach (var item in viewModel.DRs)
                {
                    var getDeliveryReceipts = selectedReports[item.Id];

                    if (getDeliveryReceipts == null)
                    {
                        return NotFound();
                    }

                    getDeliveryReceipts.FreightAmountPaid += item.Amount;

                    cVTradePaymentModel.Add(
                        new FilprideCVTradePayment
                        {
                            DocumentId = getDeliveryReceipts.DeliveryReceiptId,
                            DocumentType = "DR",
                            CheckVoucherId = cvh.CheckVoucherHeaderId,
                            AmountPaid = item.Amount
                        });
                }

                await _dbContext.AddRangeAsync(cVTradePaymentModel, cancellationToken);

                #endregion -- Partial payment of DR's

                #region -- Uploading file --

                if (file != null && file.Length > 0)
                {
                    cvh.SupportingFileSavedFileName = GenerateFileNameToSave(file.FileName);
                    cvh.SupportingFileSavedUrl = await _cloudStorageService.UploadFileAsync(file, cvh.SupportingFileSavedFileName!);
                }

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(cvh.CreatedBy!, $"Created new check voucher# {cvh.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                TempData["success"] = $"Check voucher trade #{cvh.CheckVoucherHeaderNo} created successfully";
                await transaction.CommitAsync(cancellationToken);
                return RedirectToAction(nameof(Index));

                #endregion -- Uploading file --
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create hauler payment. Error: {ErrorMessage}, Stack: {StackTrace}. Created by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        public async Task<IActionResult> GetCommissioneeDRs(int? commissioneeId, int? cvId, CancellationToken cancellationToken)
        {

            var query = _dbContext.FilprideDeliveryReceipts
                .Where(dr => commissioneeId == dr.CommissioneeId
                             && !dr.IsCommissionPaid
                             && dr.PostedBy != null);

            var drAmountPaid = 0m;
            var drIds = new List<int>();

            if (cvId != null)
            {
                drIds = await _dbContext.FilprideCVTradePayments
                    .Where(cvp => cvp.CheckVoucherId == cvId && cvp.DocumentType == "DR")
                    .Select(cvp => cvp.DocumentId)
                    .ToListAsync(cancellationToken);

                drAmountPaid = await _dbContext.FilprideCVTradePayments
                    .Where(cvp => cvp.CheckVoucherId == cvId && cvp.DocumentType == "DR")
                    .SumAsync(cvp => cvp.AmountPaid, cancellationToken);

                query = query.Union(_dbContext.FilprideDeliveryReceipts
                    .Where(dr => commissioneeId == dr.CommissioneeId && drIds.Contains(dr.DeliveryReceiptId)));
            }

            var deliverReceipt = await query
                .Include(dr => dr.CustomerOrderSlip)
                .Include(dr => dr.Commissionee)
                .OrderBy(dr => dr.DeliveryReceiptNo)
                .ToListAsync(cancellationToken);

            deliverReceipt = deliverReceipt
                .Where(dr => drIds.Contains(dr.DeliveryReceiptId) || dr.CommissionAmountPaid < GetCommissionNetOfEwtAmount(dr))
                .ToList();

            var drPaymentLookup = cvId != null
                ? (await _dbContext.FilprideCVTradePayments
                    .Where(cvp => cvp.CheckVoucherId == cvId && cvp.DocumentType == "DR")
                    .ToListAsync(cancellationToken))
                    .GroupBy(cvp => cvp.DocumentId)
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.AmountPaid))
                : new Dictionary<int, decimal>();

            if (!deliverReceipt.Any())
            {
                return Json(null);
            }

            var drList = deliverReceipt
                .OrderBy(x => x.DeliveryReceiptNo)
                .Select(dr =>
                {
                    var netOfVatAmount = dr.CustomerOrderSlip!.CommissioneeVatType == SD.VatType_Vatable
                        ? _unitOfWork.FilprideReceivingReport.ComputeNetOfVat(dr.CommissionAmount)
                        : dr.CommissionAmount;

                    var ewtAmount = dr.CustomerOrderSlip!.CommissioneeTaxType == SD.TaxType_WithTax
                        ? _unitOfWork.FilprideReceivingReport.ComputeEwtAmount(netOfVatAmount, dr.Commissionee?.WithholdingTaxPercent ?? 0m)
                        : 0m;

                    var netOfEwtAmount = dr.CustomerOrderSlip!.CommissioneeTaxType == SD.TaxType_WithTax
                        ? _unitOfWork.FilprideReceivingReport.ComputeNetOfEwt(dr.CommissionAmount, ewtAmount)
                        : dr.CommissionAmount;

                    var thisDrAmountPaid = drPaymentLookup.TryGetValue(dr.DeliveryReceiptId, out var paid) ? paid : 0m;

                    return new
                    {
                        Id = dr.DeliveryReceiptId,
                        dr.DeliveryReceiptNo,
                        dr.ManualDrNo,
                        AmountPaid = dr.CommissionAmountPaid.ToString(SD.Four_Decimal_Format),
                        Balance = (netOfEwtAmount - dr.CommissionAmountPaid + thisDrAmountPaid).ToString(SD.Four_Decimal_Format),
                        NetOfEwtAmount = netOfEwtAmount.ToString(SD.Four_Decimal_Format)
                    };
                }).ToList();

            return Json(drList);
        }

        public async Task<IActionResult> GetHaulerDRs(int? haulerId, int? cvId, CancellationToken cancellationToken)
        {

            var query = _dbContext.FilprideDeliveryReceipts
                .Where(dr => true
                             && dr.HaulerId == haulerId
                             && !dr.IsFreightPaid
                             && dr.PostedBy != null);

            var drAmountPaid = 0m;
            var drIds = new List<int>();

            if (cvId != null)
            {
                drIds = await _dbContext.FilprideCVTradePayments
                    .Where(cvp => cvp.CheckVoucherId == cvId && cvp.DocumentType == "DR")
                    .Select(cvp => cvp.DocumentId)
                    .ToListAsync(cancellationToken);

                drAmountPaid = await _dbContext.FilprideCVTradePayments
                    .Where(cvp => cvp.CheckVoucherId == cvId && cvp.DocumentType == "DR")
                    .SumAsync(cvp => cvp.AmountPaid, cancellationToken);

                query = query.Union(_dbContext.FilprideDeliveryReceipts
                    .Where(dr => dr.HaulerId == haulerId && drIds.Contains(dr.DeliveryReceiptId)));
            }

            var deliverReceipt = await query
                .Include(dr => dr.Hauler)
                .OrderBy(dr => dr.DeliveryReceiptNo)
                .ToListAsync(cancellationToken);

            deliverReceipt = deliverReceipt
                .Where(dr => drIds.Contains(dr.DeliveryReceiptId) || dr.FreightAmountPaid < GetFreightNetOfEwtAmount(dr))
                .ToList();

            if (!deliverReceipt.Any())
            {
                return Json(null);
            }

            var drPaymentLookup = cvId != null
                ? (await _dbContext.FilprideCVTradePayments
                    .Where(cvp => cvp.CheckVoucherId == cvId && cvp.DocumentType == "DR")
                    .ToListAsync(cancellationToken))
                    .GroupBy(cvp => cvp.DocumentId)
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.AmountPaid))
                : new Dictionary<int, decimal>();

            var drList = deliverReceipt
                .OrderBy(x => x.DeliveryReceiptNo)
                .Select(dr =>
                {
                    var netOfVatAmount = dr.HaulerVatType == SD.VatType_Vatable
                        ? _unitOfWork.FilprideReceivingReport.ComputeNetOfVat(dr.FreightAmount)
                        : dr.FreightAmount;

                    var ewtAmount = dr.HaulerTaxType == SD.TaxType_WithTax
                        ? _unitOfWork.FilprideReceivingReport.ComputeEwtAmount(netOfVatAmount, dr.Hauler?.WithholdingTaxPercent ?? 0m)
                        : 0.0000m;

                    var netOfEwtAmount = dr.HaulerTaxType == SD.TaxType_WithTax
                        ? _unitOfWork.FilprideReceivingReport.ComputeNetOfEwt(dr.FreightAmount, ewtAmount)
                        : dr.FreightAmount;

                    var thisDrAmountPaid = drPaymentLookup.TryGetValue(dr.DeliveryReceiptId, out var paid) ? paid : 0m;

                    return new
                    {
                        Id = dr.DeliveryReceiptId,
                        dr.DeliveryReceiptNo,
                        dr.ManualDrNo,
                        AmountPaid = dr.FreightAmountPaid.ToString(SD.Four_Decimal_Format),
                        Balance = (netOfEwtAmount - dr.FreightAmountPaid + thisDrAmountPaid).ToString(SD.Four_Decimal_Format),
                        NetOfEwtAmount = netOfEwtAmount.ToString(SD.Four_Decimal_Format)
                    };
                }).ToList();

            return Json(drList);
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeEditCommissionPayment))]
        [HttpGet]
        public async Task<IActionResult> EditCommissionPayment(int? id, CancellationToken cancellationToken)
        {
            if (id == null)
            {
                return NotFound();
            }

            try
            {

                var existingHeaderModel = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(cvh => cvh.CheckVoucherHeaderId == id, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                var minDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);
                if (await _unitOfWork.IsPeriodPostedAsync(Module.CheckVoucher, existingHeaderModel.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot edit this record because the period {existingHeaderModel.Date:MMM yyyy} is already closed.");
                }

                CommissionPaymentViewModel model = new()
                {
                    CvId = existingHeaderModel.CheckVoucherHeaderId,
                    SupplierId = existingHeaderModel.SupplierId ?? 0,
                    Payee = existingHeaderModel.Payee!,
                    SupplierAddress = existingHeaderModel.Supplier!.SupplierAddress,
                    SupplierTinNo = existingHeaderModel.Supplier.SupplierTin,
                    TransactionDate = existingHeaderModel.Date,
                    BankId = existingHeaderModel.BankId,
                    CheckNo = existingHeaderModel.CheckNo!,
                    CheckDate = existingHeaderModel.CheckDate ?? DateOnly.MinValue,
                    Particulars = existingHeaderModel.Particulars!,
                    DRs = [],
                    Suppliers =
                        await _unitOfWork.GetFilprideCommissioneeListAsyncById(cancellationToken),
                    BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken),
                    COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken),
                    OldCVNo = existingHeaderModel.OldCvNo,
                    SiNo = existingHeaderModel.SINo?.FirstOrDefault(),
                    Type = existingHeaderModel.Type,
                    Documentation = CheckVoucherDocumentationService.FromHeader(existingHeaderModel),
                    MinDate = minDate
                };

                await _documentationService.PrepareAsync(
                    model.Documentation,
                    existingHeaderModel.Type,
                    existingHeaderModel.DocumentedByCompanyName,
                    cancellationToken);

                var existingDetails = await _dbContext.FilprideCheckVoucherDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                model.DefaultPayableAmount = GetDetailAccountAmount(existingDetails, _commissionPayableAccountNo, isDebit: true);
                model.CashInBankAmount = GetDetailAccountAmount(existingDetails, _cashInBankAccountNo, isDebit: false);

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == id && cv.DocumentType == "DR")
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    model.DRs.Add(new DRDetailsViewModel
                    {
                        Id = item.DocumentId,
                        Amount = item.AmountPaid
                    });
                }

                model.AdditionalAccountingEntries = existingDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId &&
                                !d.IsDisplayEntry &&
                                d.AccountNo != _commissionPayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo)
                    .Select(d => new CheckVoucherTradeAccountingEntryViewModel
                    {
                        AccountNumber = d.AccountNo,
                        AccountTitle = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit
                    })
                    .ToList();

                return View(model);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to fetch cv trade commission. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                return RedirectToAction(nameof(Index));
            }
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeEditCommissionPayment))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditCommissionPayment(CommissionPaymentViewModel viewModel, IFormFile? file, CancellationToken cancellationToken)
        {

            viewModel.Suppliers = await _unitOfWork.GetFilprideCommissioneeListAsyncById(cancellationToken);
            viewModel.BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken);
            viewModel.COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken);
            viewModel.MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);

            var existingHeaderModel = await _unitOfWork.FilprideCheckVoucher
                .GetAsync(cv => cv.CheckVoucherHeaderId == viewModel.CvId, cancellationToken);

            if (existingHeaderModel == null)
            {
                return NotFound();
            }

            viewModel.Type = existingHeaderModel.Type;
            string? documentationError = await _documentationService.ValidateAndNormalizeAsync(
                existingHeaderModel.Type,
                viewModel.Documentation,
                existingHeaderModel.DocumentedByCompanyName,
                cancellationToken);
            if (documentationError != null)
            {
                ModelState.AddModelError(string.Empty, documentationError);
            }
            await _documentationService.PrepareAsync(
                viewModel.Documentation,
                existingHeaderModel.Type,
                existingHeaderModel.DocumentedByCompanyName,
                cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                #region --Saving the default entries

                #region -- Get Supplier

                var supplier = await _unitOfWork.FilprideSupplier
                    .GetAsync(po => po.SupplierId == viewModel.SupplierId, cancellationToken);

                if (supplier == null)
                {
                    return NotFound();
                }

                #endregion -- Get Supplier

                #region -- Get bank account

                var bank = await _unitOfWork.FilprideBankAccount
                    .GetAsync(b => b.BankAccountId == viewModel.BankId, cancellationToken);

                if (bank == null)
                {
                    return NotFound();
                }

                #endregion -- Get bank account

                var cashInBank = GetAccountAmount(viewModel.AccountNumber, _cashInBankAccountNo, viewModel.Debit, viewModel.Credit, isDebit: false);
                existingHeaderModel.Date = viewModel.TransactionDate;
                existingHeaderModel.SupplierId = viewModel.SupplierId;
                existingHeaderModel.Particulars = viewModel.Particulars;
                existingHeaderModel.BankId = viewModel.BankId;
                existingHeaderModel.CheckNo = viewModel.CheckNo;
                existingHeaderModel.Category = "Trade";
                existingHeaderModel.Payee = viewModel.Payee;
                existingHeaderModel.CheckDate = viewModel.CheckDate;
                existingHeaderModel.CheckAmount = cashInBank;
                existingHeaderModel.Total = cashInBank;
                existingHeaderModel.EditedBy = GetUserFullName();
                existingHeaderModel.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();
                existingHeaderModel.SupplierName = supplier.SupplierName;
                existingHeaderModel.Address = viewModel.SupplierAddress;
                existingHeaderModel.Tin = viewModel.SupplierTinNo;
                existingHeaderModel.BankAccountName = bank.AccountName;
                existingHeaderModel.BankAccountNumber = bank.AccountNo;
                existingHeaderModel.SINo = [viewModel.SiNo ?? string.Empty];
                existingHeaderModel.VatType = supplier.VatType;
                existingHeaderModel.TaxType = supplier.TaxType;
                existingHeaderModel.TaxPercent = supplier.WithholdingTaxPercent ?? 0m;
                CheckVoucherDocumentationService.Apply(existingHeaderModel, viewModel.Documentation);

                #endregion --Saving the default entries

                #region --CV Details Entry

                var existingDetailsModel = await _dbContext.FilprideCheckVoucherDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                _dbContext.RemoveRange(existingDetailsModel);
                await _unitOfWork.SaveAsync(cancellationToken);

                var details = new List<FilprideCheckVoucherDetail>();

                var accountNames = (await _unitOfWork.FilprideCheckVoucher.GetListOfAccountTitleDto(cancellationToken))
                    .ToDictionary(a => a.AccountNumber, a => a.AccountName);
                for (var i = 0; i < viewModel.AccountNumber.Length; i++)
                {
                    if (viewModel.Debit[i] == 0 && viewModel.Credit[i] == 0)
                    {
                        continue;
                    }

                    SubAccountType? subAccountType;
                    int? subAccountId;
                    string? subAccountName;

                    if (viewModel.AccountTitle[i].Contains("Cash in Bank"))
                    {
                        subAccountType = SubAccountType.BankAccount;
                        subAccountId = viewModel.BankId!;
                        subAccountName = $"{bank.AccountNo} {bank.AccountName}";
                    }
                    else
                    {
                        subAccountType = SubAccountType.Supplier;
                        subAccountId = viewModel.SupplierId;
                        subAccountName = supplier.SupplierName;
                    }

                    details.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = viewModel.AccountNumber[i],
                            AccountName = accountNames.GetValueOrDefault(viewModel.AccountNumber[i]) ?? throw new ArgumentException($"Account title '{viewModel.AccountNumber[i]}' not found."),
                            Debit = viewModel.Debit[i],
                            Credit = viewModel.Credit[i],
                            TransactionNo = existingHeaderModel.CheckVoucherHeaderNo!,
                            CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                            SubAccountType = subAccountType,
                            SubAccountId = subAccountId,
                            SubAccountName = subAccountName,
                        });
                }

                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(details, cancellationToken);

                #endregion --CV Details Entry

                #region -- Additional details entry

                var drAllocations = viewModel.DRs.ToDictionary(item => item.Id, item => item.Amount);
                var selectedReports = await _dbContext.FilprideDeliveryReceipts
                    .Include(dr => dr.CustomerOrderSlip)
                    .Include(dr => dr.Commissionee)
                    .Include(dr => dr.Hauler)
                    .Where(dr => drAllocations.Keys.Contains(dr.DeliveryReceiptId))
                    .ToDictionaryAsync(dr => dr.DeliveryReceiptId, cancellationToken);
                if (selectedReports.Count != drAllocations.Count || selectedReports.Values.Any(dr =>
                        dr.CustomerOrderSlip == null || dr.Commissionee == null || dr.CommissioneeId != viewModel.SupplierId))
                {
                    throw new ArgumentException("A selected DR or its tax source is missing or belongs to another payee.");
                }

                var previousAllocations = await _dbContext.FilprideCVTradePayments
                    .Where(payment => payment.CheckVoucherId == existingHeaderModel.CheckVoucherHeaderId && payment.DocumentType == "DR")
                    .GroupBy(payment => payment.DocumentId)
                    .Select(group => new { Id = group.Key, Amount = group.Sum(payment => payment.AmountPaid) })
                    .ToDictionaryAsync(payment => payment.Id, payment => payment.Amount, cancellationToken);
                var displayAmounts = TradeVoucherDisplayCalculator.Calculate(drAllocations.Select(allocation =>
                {
                    var dr = selectedReports[allocation.Key];
                    if (allocation.Value > GetCommissionNetOfEwtAmount(dr) - dr.CommissionAmountPaid + previousAllocations.GetValueOrDefault(allocation.Key))
                    {
                        throw new ArgumentException($"Payment allocation exceeds the remaining balance of DR '{dr.DeliveryReceiptNo}'.");
                    }
                    return (dr.CommissionAmount,
                        dr.CustomerOrderSlip!.CommissioneeVatType == SD.VatType_Vatable,
                        dr.CustomerOrderSlip.CommissioneeTaxType == SD.TaxType_WithTax,
                        dr.Commissionee!.WithholdingTaxPercent ?? 0m, allocation.Value);
                }));

                var manualDisplayEntries = details
                    .Where(d => !d.IsDisplayEntry &&
                                d.AccountNo != _commissionPayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo)
                    .Select(d => new FilprideCheckVoucherDetail
                    {
                        AccountNo = d.AccountNo,
                        AccountName = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit,
                        TransactionNo = d.TransactionNo,
                        CheckVoucherHeaderId = d.CheckVoucherHeaderId,
                        SubAccountType = d.SubAccountType,
                        SubAccountId = d.SubAccountId,
                        SubAccountName = d.SubAccountName,
                        IsDisplayEntry = true
                    })
                    .ToList();
                var commissionDetail = details.FirstOrDefault(d => !d.IsDisplayEntry && d.AccountNo == _commissionPayableAccountNo);

                if (commissionDetail != null)
                {
                    var baseAmount = displayAmounts.BaseAmount;
                    var inputVat = displayAmounts.InputVat;

                    if (existingHeaderModel.CheckVoucherHeaderNo != null)
                    {
                        details.Add(
                            new FilprideCheckVoucherDetail
                        {
                            AccountNo = commissionDetail.AccountNo,
                            AccountName = commissionDetail.AccountName,
                            Debit = baseAmount,
                            Credit = 0.00m,
                            TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                            SubAccountType = SubAccountType.Supplier,
                            SubAccountId = viewModel.SupplierId,
                            SubAccountName = supplier.SupplierName,
                            IsDisplayEntry = true
                        });

                        if (inputVat != 0)
                        {
                            details.Add(
                            new FilprideCheckVoucherDetail
                            {
                                AccountNo = "101060200",
                                AccountName = "Vat - Input",
                                Debit = inputVat,
                                Credit = 0.00m,
                                TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                                CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                                IsDisplayEntry = true
                            });
                        }

                        foreach (var withholding in displayAmounts.WithholdingByAccount)
                        {
                            var withholdingTaxAccountNo = withholding.Key;
                            var getWithholdingTaxTitle = await _dbContext.FilprideChartOfAccounts
                                .FirstOrDefaultAsync(x => x.AccountNumber == withholdingTaxAccountNo, cancellationToken)
                                ?? throw new ArgumentException($"Account title '{withholdingTaxAccountNo}' not found.");
                            details.Add(
                                new FilprideCheckVoucherDetail
                            {
                                AccountNo = getWithholdingTaxTitle.AccountNumber!,
                                AccountName = getWithholdingTaxTitle.AccountName,
                                Debit = 0.00m,
                                Credit = withholding.Value,
                                TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                                CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                                IsDisplayEntry = true
                            });
                        }

                        details.AddRange(manualDisplayEntries);

                        details.Add(
                            new FilprideCheckVoucherDetail
                        {
                            AccountNo = _cashInBankAccountNo,
                            AccountName = "Cash in Bank",
                            Debit = 0.00m,
                            Credit = cashInBank,
                            TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                            SubAccountType = SubAccountType.BankAccount,
                            SubAccountId = viewModel.BankId,
                            SubAccountName = $"{bank.AccountNo} {bank.AccountName}",
                            IsDisplayEntry = true
                        });
                    }
                    else
                    {
                        throw new Exception("Check voucher header no. not found!");
                    }
                }
                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(details, cancellationToken);

                #endregion -- Additional details entry

                #region -- Partial payment

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == existingHeaderModel.CheckVoucherHeaderId && cv.DocumentType == "DR")
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    var deliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                        .GetAsync(dr => dr.DeliveryReceiptId == item.DocumentId, cancellationToken);

                    if (deliveryReceipt == null)
                    {
                        return NotFound();
                    }

                    deliveryReceipt.CommissionAmountPaid -= item.AmountPaid;
                }

                _dbContext.RemoveRange(getCheckVoucherTradePayment);
                await _unitOfWork.SaveAsync(cancellationToken);

                var cvTradePaymentModel = new List<FilprideCVTradePayment>();
                foreach (var item in viewModel.DRs)
                {
                    var getDeliveryReceipt = selectedReports[item.Id];

                    if (getDeliveryReceipt == null)
                    {
                        return NotFound();
                    }

                    getDeliveryReceipt.CommissionAmountPaid += item.Amount;

                    cvTradePaymentModel.Add(
                        new FilprideCVTradePayment
                        {
                            DocumentId = getDeliveryReceipt.DeliveryReceiptId,
                            DocumentType = "DR",
                            CheckVoucherId = existingHeaderModel.CheckVoucherHeaderId,
                            AmountPaid = item.Amount
                        });
                }

                await _dbContext.AddRangeAsync(cvTradePaymentModel, cancellationToken);
                await _unitOfWork.SaveAsync(cancellationToken);

                #endregion -- Partial payment

                #region -- Uploading file --

                if (file != null && file.Length > 0)
                {
                    existingHeaderModel.SupportingFileSavedFileName = GenerateFileNameToSave(file.FileName);
                    existingHeaderModel.SupportingFileSavedUrl = await _cloudStorageService.UploadFileAsync(file, existingHeaderModel.SupportingFileSavedFileName!);
                }

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(existingHeaderModel.EditedBy!, $"Edited check voucher# {existingHeaderModel.CheckVoucherHeaderNo}", "Check Voucher");
                await _dbContext.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await _dbContext.SaveChangesAsync(cancellationToken);  // await the SaveChangesAsync method
                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Trade edited successfully";
                return RedirectToAction(nameof(Index));

                #endregion -- Uploading file --
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit commission payment. Error: {ErrorMessage}, Stack: {StackTrace}. Edited by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeEditHaulerPayment))]
        [HttpGet]
        public async Task<IActionResult> EditHaulerPayment(int? id, CancellationToken cancellationToken)
        {
            if (id == null)
            {
                return NotFound();
            }

            try
            {

                var existingHeaderModel = await _unitOfWork.FilprideCheckVoucher
                    .GetAsync(cvh => cvh.CheckVoucherHeaderId == id, cancellationToken);

                if (existingHeaderModel == null)
                {
                    return NotFound();
                }

                var minDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);

                if (await _unitOfWork.IsPeriodPostedAsync(Module.CheckVoucher, existingHeaderModel.Date, cancellationToken))
                {
                    throw new ArgumentException(
                        $"Cannot edit this record because the period {existingHeaderModel.Date:MMM yyyy} is already closed.");
                }

                HaulerPaymentViewModel model = new()
                {
                    CvId = existingHeaderModel.CheckVoucherHeaderId,
                    SupplierId = existingHeaderModel.SupplierId ?? 0,
                    Payee = existingHeaderModel.Payee!,
                    SupplierAddress = existingHeaderModel.Supplier!.SupplierAddress,
                    SupplierTinNo = existingHeaderModel.Supplier.SupplierTin,
                    TransactionDate = existingHeaderModel.Date,
                    BankId = existingHeaderModel.BankId,
                    CheckNo = existingHeaderModel.CheckNo!,
                    CheckDate = existingHeaderModel.CheckDate ?? DateOnly.MinValue,
                    Particulars = existingHeaderModel.Particulars!,
                    DRs = [],
                    Suppliers = await _unitOfWork.GetFilprideHaulerListAsyncById(cancellationToken),
                    BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken),
                    COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken),
                    OldCVNo = existingHeaderModel.OldCvNo,
                    SiNo = existingHeaderModel.SINo?.FirstOrDefault(),
                    Type = existingHeaderModel.Type,
                    Documentation = CheckVoucherDocumentationService.FromHeader(existingHeaderModel),
                    MinDate = minDate
                };

                await _documentationService.PrepareAsync(
                    model.Documentation,
                    existingHeaderModel.Type,
                    existingHeaderModel.DocumentedByCompanyName,
                    cancellationToken);

                var existingDetails = await _dbContext.FilprideCheckVoucherDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                model.DefaultPayableAmount = GetDetailAccountAmount(existingDetails, _haulingPayableAccountNo, isDebit: true);
                model.CashInBankAmount = GetDetailAccountAmount(existingDetails, _cashInBankAccountNo, isDebit: false);

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == id && cv.DocumentType == "DR")
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    model.DRs.Add(new DRDetailsViewModel
                    {
                        Id = item.DocumentId,
                        Amount = item.AmountPaid
                    });
                }

                model.AdditionalAccountingEntries = existingDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId &&
                                !d.IsDisplayEntry &&
                                d.AccountNo != _haulingPayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo)
                    .Select(d => new CheckVoucherTradeAccountingEntryViewModel
                    {
                        AccountNumber = d.AccountNo,
                        AccountTitle = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit
                    })
                    .ToList();

                return View(model);
            }
            catch (Exception ex)
            {
                TempData["error"] = ex.Message;
                _logger.LogError(ex, "Failed to fetch cv trade hauler. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                return RedirectToAction(nameof(Index));
            }
        }

        [Authorize(Policy = nameof(CheckVoucherTrade.CheckVoucherTradeEditHaulerPayment))]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditHaulerPayment(HaulerPaymentViewModel viewModel, IFormFile? file, CancellationToken cancellationToken)
        {

            viewModel.Suppliers = await _unitOfWork.GetFilprideHaulerListAsyncById(cancellationToken);
            viewModel.BankAccounts = await _unitOfWork.GetFilprideBankAccountListById(cancellationToken);
            viewModel.COA = await GetTradeAccountingEntryOptionsAsync(cancellationToken);
            viewModel.MinDate = await _unitOfWork.GetMinimumPeriodBasedOnThePostedPeriods(Module.CheckVoucher, cancellationToken);

            var existingHeaderModel = await _unitOfWork.FilprideCheckVoucher
                .GetAsync(cv => cv.CheckVoucherHeaderId == viewModel.CvId, cancellationToken);

            if (existingHeaderModel == null)
            {
                return NotFound();
            }

            viewModel.Type = existingHeaderModel.Type;
            string? documentationError = await _documentationService.ValidateAndNormalizeAsync(
                existingHeaderModel.Type,
                viewModel.Documentation,
                existingHeaderModel.DocumentedByCompanyName,
                cancellationToken);
            if (documentationError != null)
            {
                ModelState.AddModelError(string.Empty, documentationError);
            }
            await _documentationService.PrepareAsync(
                viewModel.Documentation,
                existingHeaderModel.Type,
                existingHeaderModel.DocumentedByCompanyName,
                cancellationToken);

            if (!ModelState.IsValid)
            {
                TempData["warning"] = "The information provided was invalid.";
                return View(viewModel);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                #region --Saving the default entries

                #region -- Get Supplier

                var supplier = await _unitOfWork.FilprideSupplier
                    .GetAsync(po => po.SupplierId == viewModel.SupplierId, cancellationToken);

                if (supplier == null)
                {
                    return NotFound();
                }

                #endregion -- Get Supplier

                #region -- Get bank account

                var bank = await _unitOfWork.FilprideBankAccount
                    .GetAsync(b => b.BankAccountId == viewModel.BankId, cancellationToken);

                if (bank == null)
                {
                    return NotFound();
                }

                #endregion -- Get bank account

                var cashInBank = GetAccountAmount(viewModel.AccountNumber, _cashInBankAccountNo, viewModel.Debit, viewModel.Credit, isDebit: false);
                existingHeaderModel.Date = viewModel.TransactionDate;
                existingHeaderModel.SupplierId = viewModel.SupplierId;
                existingHeaderModel.Total = cashInBank;
                existingHeaderModel.Particulars = viewModel.Particulars;
                existingHeaderModel.BankId = viewModel.BankId;
                existingHeaderModel.CheckNo = viewModel.CheckNo;
                existingHeaderModel.Category = "Trade";
                existingHeaderModel.Payee = viewModel.Payee;
                existingHeaderModel.CheckDate = viewModel.CheckDate;
                existingHeaderModel.CheckAmount = cashInBank;
                existingHeaderModel.EditedBy = GetUserFullName();
                existingHeaderModel.EditedDate = DateTimeHelper.GetCurrentPhilippineTime();
                existingHeaderModel.SupplierName = supplier.SupplierName;
                existingHeaderModel.Address = viewModel.SupplierAddress;
                existingHeaderModel.Tin = viewModel.SupplierTinNo;
                existingHeaderModel.BankAccountName = bank.AccountName;
                existingHeaderModel.BankAccountNumber = bank.AccountNo;
                existingHeaderModel.SINo = [viewModel.SiNo ?? string.Empty];
                existingHeaderModel.VatType = supplier.VatType;
                existingHeaderModel.TaxType = supplier.TaxType;
                existingHeaderModel.TaxPercent = supplier.WithholdingTaxPercent ?? 0m;
                CheckVoucherDocumentationService.Apply(existingHeaderModel, viewModel.Documentation);

                #endregion --Saving the default entries

                #region --CV Details Entry

                var existingDetailsModel = await _dbContext.FilprideCheckVoucherDetails
                    .Where(d => d.CheckVoucherHeaderId == existingHeaderModel.CheckVoucherHeaderId)
                    .ToListAsync(cancellationToken);

                _dbContext.RemoveRange(existingDetailsModel);
                await _unitOfWork.SaveAsync(cancellationToken);

                var details = new List<FilprideCheckVoucherDetail>();

                var accountNames = (await _unitOfWork.FilprideCheckVoucher.GetListOfAccountTitleDto(cancellationToken))
                    .ToDictionary(a => a.AccountNumber, a => a.AccountName);
                for (var i = 0; i < viewModel.AccountNumber.Length; i++)
                {
                    if (viewModel.Debit[i] == 0 && viewModel.Credit[i] == 0)
                    {
                        continue;
                    }

                    SubAccountType? subAccountType;
                    int? subAccountId;
                    string? subAccountName = null;

                    if (viewModel.AccountTitle[i].Contains("Cash in Bank"))
                    {
                        subAccountType = SubAccountType.BankAccount;
                        subAccountId = viewModel.BankId!;
                        subAccountName = $"{bank.AccountNo} {bank.AccountName}";
                    }
                    else
                    {
                        subAccountType = SubAccountType.Supplier;
                        subAccountId = viewModel.SupplierId;
                        subAccountName = supplier.SupplierName;
                    }

                    details.Add(
                        new FilprideCheckVoucherDetail
                        {
                            AccountNo = viewModel.AccountNumber[i],
                            AccountName = accountNames.GetValueOrDefault(viewModel.AccountNumber[i]) ?? throw new ArgumentException($"Account title '{viewModel.AccountNumber[i]}' not found."),
                            Debit = viewModel.Debit[i],
                            Credit = viewModel.Credit[i],
                            TransactionNo = existingHeaderModel.CheckVoucherHeaderNo!,
                            CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                            SubAccountType = subAccountType,
                            SubAccountId = subAccountId,
                            SubAccountName = subAccountName,
                        });
                }

                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(details, cancellationToken);

                #endregion --CV Details Entry

                #region -- Additional details entry

                var drAllocations = viewModel.DRs.ToDictionary(item => item.Id, item => item.Amount);
                var selectedReports = await _dbContext.FilprideDeliveryReceipts
                    .Include(dr => dr.CustomerOrderSlip)
                    .Include(dr => dr.Commissionee)
                    .Include(dr => dr.Hauler)
                    .Where(dr => drAllocations.Keys.Contains(dr.DeliveryReceiptId))
                    .ToDictionaryAsync(dr => dr.DeliveryReceiptId, cancellationToken);
                if (selectedReports.Count != drAllocations.Count || selectedReports.Values.Any(dr =>
                        dr.Hauler == null || dr.HaulerId != viewModel.SupplierId))
                {
                    throw new ArgumentException("A selected DR or its tax source is missing or belongs to another payee.");
                }

                var previousAllocations = await _dbContext.FilprideCVTradePayments
                    .Where(payment => payment.CheckVoucherId == existingHeaderModel.CheckVoucherHeaderId && payment.DocumentType == "DR")
                    .GroupBy(payment => payment.DocumentId)
                    .Select(group => new { Id = group.Key, Amount = group.Sum(payment => payment.AmountPaid) })
                    .ToDictionaryAsync(payment => payment.Id, payment => payment.Amount, cancellationToken);
                var displayAmounts = TradeVoucherDisplayCalculator.Calculate(drAllocations.Select(allocation =>
                {
                    var dr = selectedReports[allocation.Key];
                    if (allocation.Value > GetFreightNetOfEwtAmount(dr) - dr.FreightAmountPaid + previousAllocations.GetValueOrDefault(allocation.Key))
                    {
                        throw new ArgumentException($"Payment allocation exceeds the remaining balance of DR '{dr.DeliveryReceiptNo}'.");
                    }
                    return (dr.FreightAmount, dr.HaulerVatType == SD.VatType_Vatable,
                        dr.HaulerTaxType == SD.TaxType_WithTax, dr.Hauler!.WithholdingTaxPercent ?? 0m, allocation.Value);
                }));

                var manualDisplayEntries = details
                    .Where(d => !d.IsDisplayEntry &&
                                d.AccountNo != _haulingPayableAccountNo &&
                                d.AccountNo != _cashInBankAccountNo)
                    .Select(d => new FilprideCheckVoucherDetail
                    {
                        AccountNo = d.AccountNo,
                        AccountName = d.AccountName,
                        Debit = d.Debit,
                        Credit = d.Credit,
                        TransactionNo = d.TransactionNo,
                        CheckVoucherHeaderId = d.CheckVoucherHeaderId,
                        SubAccountType = d.SubAccountType,
                        SubAccountId = d.SubAccountId,
                        SubAccountName = d.SubAccountName,
                        IsDisplayEntry = true
                    })
                    .ToList();
                var haulingDetail = details.FirstOrDefault(d => !d.IsDisplayEntry && d.AccountNo == _haulingPayableAccountNo);

                if (haulingDetail != null)
                {
                    var baseAmount = displayAmounts.BaseAmount;
                    var inputVat = displayAmounts.InputVat;

                    if (existingHeaderModel.CheckVoucherHeaderNo != null)
                    {
                        details.Add(
                            new FilprideCheckVoucherDetail
                        {
                            AccountNo = haulingDetail.AccountNo,
                            AccountName = haulingDetail.AccountName,
                            Debit = baseAmount,
                            Credit = 0.00m,
                            TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                            SubAccountType = SubAccountType.Supplier,
                            SubAccountId = viewModel.SupplierId,
                            SubAccountName = supplier.SupplierName,
                            IsDisplayEntry = true
                        });

                        if (inputVat != 0)
                        {
                            details.Add(
                            new FilprideCheckVoucherDetail
                            {
                                AccountNo = "101060200",
                                AccountName = "Vat - Input",
                                Debit = inputVat,
                                Credit = 0.00m,
                                TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                                CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                                IsDisplayEntry = true
                            });
                        }

                        foreach (var withholding in displayAmounts.WithholdingByAccount)
                        {
                            var withholdingTaxAccountNo = withholding.Key;
                            var getWithholdingTaxTitle = await _dbContext.FilprideChartOfAccounts
                                .FirstOrDefaultAsync(x => x.AccountNumber == withholdingTaxAccountNo, cancellationToken)
                                ?? throw new ArgumentException($"Account title '{withholdingTaxAccountNo}' not found.");
                            details.Add(
                                new FilprideCheckVoucherDetail
                            {
                                AccountNo = getWithholdingTaxTitle.AccountNumber!,
                                AccountName = getWithholdingTaxTitle.AccountName,
                                Debit = 0.00m,
                                Credit = withholding.Value,
                                TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                                CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                                IsDisplayEntry = true
                            });
                        }

                        details.AddRange(manualDisplayEntries);

                        details.Add(
                            new FilprideCheckVoucherDetail
                        {
                            AccountNo = _cashInBankAccountNo,
                            AccountName = "Cash in Bank",
                            Debit = 0.00m,
                            Credit = cashInBank,
                            TransactionNo = existingHeaderModel.CheckVoucherHeaderNo,
                            CheckVoucherHeaderId = existingHeaderModel.CheckVoucherHeaderId,
                            SubAccountType = SubAccountType.BankAccount,
                            SubAccountId = viewModel.BankId,
                            SubAccountName = $"{bank.AccountNo} {bank.AccountName}",
                            IsDisplayEntry = true
                        });
                    }
                    else
                    {
                        throw new Exception("Check voucher header no. not found!");
                    }
                }
                await _dbContext.FilprideCheckVoucherDetails.AddRangeAsync(details, cancellationToken);

                #endregion -- Additional details entry

                #region -- Partial payment

                var getCheckVoucherTradePayment = await _dbContext.FilprideCVTradePayments
                    .Where(cv => cv.CheckVoucherId == existingHeaderModel.CheckVoucherHeaderId && cv.DocumentType == "DR")
                    .ToListAsync(cancellationToken);

                foreach (var item in getCheckVoucherTradePayment)
                {
                    var deliveryReceipt = await _unitOfWork.FilprideDeliveryReceipt
                        .GetAsync(dr => dr.DeliveryReceiptId == item.DocumentId, cancellationToken);

                    if (deliveryReceipt == null)
                    {
                        return NotFound();
                    }

                    deliveryReceipt.FreightAmountPaid -= item.AmountPaid;
                }

                _dbContext.RemoveRange(getCheckVoucherTradePayment);
                await _unitOfWork.SaveAsync(cancellationToken);

                var cvTradePaymentModel = new List<FilprideCVTradePayment>();
                foreach (var item in viewModel.DRs)
                {
                    var getDeliveryReceipt = selectedReports[item.Id];

                    if (getDeliveryReceipt == null)
                    {
                        return NotFound();
                    }

                    getDeliveryReceipt.FreightAmountPaid += item.Amount;

                    cvTradePaymentModel.Add(
                        new FilprideCVTradePayment
                        {
                            DocumentId = getDeliveryReceipt.DeliveryReceiptId,
                            DocumentType = "DR",
                            CheckVoucherId = existingHeaderModel.CheckVoucherHeaderId,
                            AmountPaid = item.Amount
                        });
                }

                await _dbContext.AddRangeAsync(cvTradePaymentModel, cancellationToken);
                await _unitOfWork.SaveAsync(cancellationToken);

                #endregion -- Partial payment

                #region -- Uploading file --

                if (file != null && file.Length > 0)
                {
                    existingHeaderModel.SupportingFileSavedFileName = GenerateFileNameToSave(file.FileName);
                    existingHeaderModel.SupportingFileSavedUrl = await _cloudStorageService.UploadFileAsync(file, existingHeaderModel.SupportingFileSavedFileName!);
                }

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(existingHeaderModel.EditedBy!, $"Edited check voucher# {existingHeaderModel.CheckVoucherHeaderNo}", "Check Voucher");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Trade edited successfully";
                return RedirectToAction(nameof(Index));

                #endregion -- Uploading file --
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit hauler payment. Error: {ErrorMessage}, Stack: {StackTrace}. Edited by: {UserName}",
                    ex.Message, ex.StackTrace, _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return View(viewModel);
            }
        }

        public async Task<IActionResult> CheckPOPaymentTerms(string[] poNumbers, CancellationToken cancellationToken)
        {
            bool hasCodOrPrepaid = false;
            decimal advanceAmount = 0;
            var advanceCvNos = new List<string>();

            var processedSupplierIds = new HashSet<int>();

            foreach (var poNumber in poNumbers)
            {
                var po = await _unitOfWork.FilpridePurchaseOrder
                    .GetAsync(p => p.PurchaseOrderNo == poNumber, cancellationToken);

                if (po == null || (po.Terms != SD.Terms_Cod && po.Terms != SD.Terms_Prepaid))
                {
                    continue;
                }

                hasCodOrPrepaid = true;
                if (!processedSupplierIds.Add(po.SupplierId))
                {
                    continue;
                }

                var (cvNos, amount) = await CalculateAdvanceAmount(po.SupplierId, cancellationToken);
                advanceAmount += amount;

                if (amount <= 0)
                {
                    continue;
                }

                advanceCvNos.AddRange(ParseAdvanceReferenceNumbers(cvNos));
            }

            return Json(new
            {
                hasCodOrPrepaid,
                advanceAmount,
                advanceCVNo = string.Join(", ", advanceCvNos.Distinct(StringComparer.OrdinalIgnoreCase))
            });
        }

        private async Task<(string CVNo, decimal Amount)> CalculateAdvanceAmount(int supplierId, CancellationToken cancellationToken)
        {

            var advancesVouchers = await _dbContext.FilprideCheckVoucherDetails
                .Include(cv => cv.CheckVoucherHeader)
                .Where(cv =>
                    cv.CheckVoucherHeader!.SupplierId == supplierId &&
                    cv.CheckVoucherHeader.IsAdvances &&
                    cv.CheckVoucherHeader.Total > cv.CheckVoucherHeader.AmountPaid &&
                    cv.CheckVoucherHeader.Status == nameof(CheckVoucherPaymentStatus.Posted) &&
                    cv.AccountNo == _advancesToSupplierAccountNo &&
                    true)
                .OrderBy(cv => cv.CheckVoucherHeader!.Date)
                .ThenBy(cv => cv.CheckVoucherHeader!.CheckVoucherHeaderNo)
                .ToListAsync(cancellationToken);

            if (advancesVouchers.Count == 0)
            {
                return (string.Empty, 0);
            }

            var advanceHeaders = advancesVouchers
                .Select(cv => cv.CheckVoucherHeader!)
                .DistinctBy(cv => cv.CheckVoucherHeaderId)
                .ToList();

            return (
                string.Join(", ", advanceHeaders.Select(cv => cv.CheckVoucherHeaderNo)),
                GetAvailableAdvanceAmount(advanceHeaders));
        }

        public async Task<IActionResult> CheckNoIsExist(
            string checkNo,
            int? bankId,
            int? cvId,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(checkNo) || !bankId.HasValue)
            {
                return Json(false);
            }

            var exists = (await _unitOfWork.FilprideCheckVoucher
                    .GetAllAsync(cv =>
                        cv.CanceledBy == null &&
                        cv.VoidedBy == null &&
                        cv.CheckNo == checkNo &&
                        cv.BankId == bankId &&
                        (!cvId.HasValue || cv.CheckVoucherHeaderId != cvId.Value), cancellationToken))
                .Any();

            return Json(exists);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GetCheckVoucherHeaderList(
            [FromForm] DataTablesParameters parameters,
            DateTime? dateFrom,
            DateTime? dateTo,
            CancellationToken cancellationToken)
        {
            try
            {

                var checkVoucherHeaders = await _unitOfWork.FilprideCheckVoucher
                    .GetAllAsync(cv => cv.Type == nameof(DocumentType.Documented) && cv.CvType != nameof(CVType.Payment), cancellationToken);

                // Apply date range filter if provided
                if (dateFrom.HasValue)
                {
                    checkVoucherHeaders = checkVoucherHeaders
                        .Where(s => s.Date >= DateOnly.FromDateTime(dateFrom.Value))
                        .ToList();
                }

                if (dateTo.HasValue)
                {
                    checkVoucherHeaders = checkVoucherHeaders
                        .Where(s => s.Date <= DateOnly.FromDateTime(dateTo.Value))
                        .ToList();
                }

                // Apply search filter if provided
                if (!string.IsNullOrEmpty(parameters.Search.Value))
                {
                    var searchValue = parameters.Search.Value.ToLower();

                    checkVoucherHeaders = checkVoucherHeaders
                        .Where(s =>
                            (s.CheckVoucherHeaderNo?.ToLower().Contains(searchValue) ?? false) ||
                            s.Date.ToString(SD.Date_Format).ToLower().Contains(searchValue) ||
                            (s.SupplierName?.ToLower().Contains(searchValue) ?? false) ||
                            (s.CvType?.ToLower().Contains(searchValue) ?? false) ||
                            (s.CreatedBy?.ToLower().Contains(searchValue) ?? false) ||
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

                    checkVoucherHeaders = checkVoucherHeaders
                        .AsQueryable()
                        .OrderBy($"{columnName} {sortDirection}")
                        .ToList();
                }

                var totalRecords = checkVoucherHeaders.Count();

                // Apply pagination - HANDLE -1 FOR "ALL"
                IEnumerable<FilprideCheckVoucherHeader> pagedCheckVoucherHeaders;

                if (parameters.Length == -1)
                {
                    // "All" selected - return all records
                    pagedCheckVoucherHeaders = checkVoucherHeaders;
                }
                else
                {
                    // Normal pagination
                    pagedCheckVoucherHeaders = checkVoucherHeaders
                        .Skip(parameters.Start)
                        .Take(parameters.Length);
                }

                var pagedData = pagedCheckVoucherHeaders
                    .Select(x => new
                    {
                        x.CheckVoucherHeaderId,
                        x.CheckVoucherHeaderNo,
                        x.Date,
                        x.SupplierName,
                        x.CvType,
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
                _logger.LogError(ex, "Failed to get check voucher headers. Error: {ErrorMessage}, Stack: {StackTrace}.",
                    ex.Message, ex.StackTrace);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ReJournalPayment(int? month, int? year, CancellationToken cancellationToken)
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (!month.HasValue || !year.HasValue)
                {
                    return BadRequest("Month and year are required.");
                }

                var cvs = await _dbContext.FilprideCheckVoucherHeaders
                    .Include(x => x.Details)
                    .Where(x =>

                        x.PostedBy != null &&
                        x.Date.Month == month &&
                        x.Date.Year == year)
                    .ToListAsync(cancellationToken);

                if (!cvs.Any())
                {
                    return Json(new { sucess = true, message = "No records were returned." });
                }

                var cvReferences = cvs
                    .Select(x => x.CheckVoucherHeaderNo!)
                    .Distinct()
                    .ToList();

                var existingGlEntries = await _dbContext.FilprideGeneralLedgerBooks
                    .Where(x => cvReferences.Contains(x.Reference))
                    .ToListAsync(cancellationToken);

                if (existingGlEntries.Count != 0)
                {
                    _dbContext.FilprideGeneralLedgerBooks.RemoveRange(existingGlEntries);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }

                foreach (var cv in cvs
                             .OrderBy(x => x.Date))
                {
                    await _unitOfWork.FilprideCheckVoucher.PostAsync(cv,
                        cv.Details!.Where(x => !x.IsDisplayEntry),
                        cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return Json(new { month, year, count = cvs.Count });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Json(new { success = false, error = ex.Message });
            }
        }
    }
}
