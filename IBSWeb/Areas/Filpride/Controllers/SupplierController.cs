using System.Linq.Dynamic.Core;
using System.Security.Claims;
using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models.Enums;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.MasterFile;
using IBS.Models;
using IBS.Services;
using IBS.Utility.Constants;
using IBS.Utility.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;

namespace IBSWeb.Areas.Filpride.Controllers
{
    [Area(nameof(Filpride))]
    public class SupplierController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<SupplierController> _logger;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ApplicationDbContext _dbContext;
        private readonly ICloudStorageService _cloudStorageService;
        private readonly ICacheService _cacheService;

        public SupplierController(IUnitOfWork unitOfWork,
            ILogger<SupplierController> logger,
            UserManager<ApplicationUser> userManager,
            ApplicationDbContext dbContext,
            ICloudStorageService cloudStorageService,
            ICacheService cacheService)
        {
            _unitOfWork = unitOfWork;
            _logger = logger;
            _userManager = userManager;
            _dbContext = dbContext;
            _cloudStorageService = cloudStorageService;
            _cacheService = cacheService;
        }

        private string GetUserFullName()
        {
            return User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value
                   ?? User.Identity?.Name!;
        }

        private string GenerateFileNameToSave(string incomingFileName)
        {
            var fileName = Path.GetFileNameWithoutExtension(incomingFileName);
            var extension = Path.GetExtension(incomingFileName);
            return $"{fileName}-{DateTimeHelper.GetCurrentPhilippineTime():yyyyMMddHHmmss}{extension}";
        }

        private async Task PopulateSupplierFormListsAsync(FilprideSupplier model, CancellationToken cancellationToken)
        {
            model.DefaultExpenses = await _dbContext.FilprideChartOfAccounts
                .Where(coa => !coa.HasChildren)
                .OrderBy(coa => coa.AccountNumber)
                .Select(s => new SelectListItem
                {
                    Value = s.AccountNumber,
                    Text = s.AccountNumber + " " + s.AccountName
                })
                .ToListAsync(cancellationToken);

            model.WithholdingTaxList = await _dbContext.FilprideChartOfAccounts
                .Where(coa => coa.AccountNumber!.Contains("2010302") && !coa.HasChildren)
                .OrderBy(coa => coa.AccountNumber)
                .Select(s => new SelectListItem
                {
                    Value = s.AccountNumber + " " + s.AccountName,
                    Text = s.AccountNumber + " " + s.AccountName
                })
                .ToListAsync(cancellationToken);

            model.PaymentTerms = await _unitOfWork.FilprideTerms.GetFilprideTermsListAsyncByCode(cancellationToken);
        }

        private void ApplyWithholdingTaxRules(FilprideSupplier model)
        {
            ModelState.Remove(nameof(model.WithholdingTaxTitle));
            model.WithholdingTaxTitle = null;

            if (model.TaxType == SD.TaxType_Exempt)
            {
                model.WithholdingTaxPercent = null;
                ModelState.Remove(nameof(model.WithholdingTaxPercent));
                return;
            }

            if (model.TaxType != SD.TaxType_WithTax)
            {
                return;
            }

            var accountNumber = model.WithholdingTaxPercent.HasValue
                ? WithholdingTaxHelper.GetAccountNumberByPercent(model.WithholdingTaxPercent.Value)
                : null;

            if (accountNumber == null)
            {
                ModelState.AddModelError(nameof(model.WithholdingTaxPercent), "Select a supported withholding tax percentage.");
                return;
            }

            model.WithholdingTaxTitle = model.WithholdingTaxList?
                .FirstOrDefault(item => item.Value.StartsWith(accountNumber + " ", StringComparison.Ordinal))?.Value;

            if (model.WithholdingTaxTitle == null)
            {
                ModelState.AddModelError(nameof(model.WithholdingTaxTitle), "The selected percentage has no matching withholding tax account. Please contact MIS.");
            }
        }

        private void ApplyEmployeeCategoryRules(FilprideSupplier model)
        {
            if (string.Equals(model.Category, "Employee", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(model.EmployeeNumber))
                {
                    ModelState.AddModelError(nameof(model.EmployeeNumber), "Employee Number is required.");
                }
                else
                {
                    model.EmployeeNumber = model.EmployeeNumber.Trim();
                }

                return;
            }

            model.EmployeeNumber = null;
        }

        public IActionResult Index(string? view)
        {
            if (view == nameof(DynamicView.Supplier))
            {
                return View("ExportIndex");
            }

            return View();
        }

        [HttpGet]
        public async Task<IActionResult> Create(CancellationToken cancellationToken)
        {
            FilprideSupplier model = new();

            await PopulateSupplierFormListsAsync(model, cancellationToken);

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(FilprideSupplier model, IFormFile? registration, IFormFile? document, CancellationToken cancellationToken)
        {

            await PopulateSupplierFormListsAsync(model, cancellationToken);
            ApplyEmployeeCategoryRules(model);
            ApplyWithholdingTaxRules(model);

            if (!ModelState.IsValid)
            {
                ModelState.AddModelError("", "Make sure to fill all the required details.");
                return View(model);
            }

            if (await _unitOfWork.FilprideSupplier.IsSupplierExistAsync(model.SupplierName, model.Category,
                    cancellationToken))
            {
                ModelState.AddModelError("SupplierName", "Supplier already exist.");
                return View(model);
            }

            if (await _unitOfWork.FilprideSupplier.IsTinNoExistAsync(model.SupplierTin, model.Branch!,
                    model.Category, cancellationToken))
            {
                ModelState.AddModelError("SupplierTin", "Tin number already exist.");
                return View(model);
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                if (registration != null && registration.Length > 0)
                {
                    model.ProofOfRegistrationFileName = GenerateFileNameToSave(registration.FileName);
                    model.ProofOfRegistrationFilePath = await _cloudStorageService.UploadFileAsync(registration, model.ProofOfRegistrationFileName!);
                }

                if (document != null && document.Length > 0)
                {
                    model.ProofOfExemptionFileName = GenerateFileNameToSave(document.FileName);
                    model.ProofOfExemptionFilePath = await _cloudStorageService.UploadFileAsync(document, model.ProofOfExemptionFileName!);
                }

                model.SupplierCode = await _unitOfWork.FilprideSupplier.GenerateCodeAsync(cancellationToken);
                model.CreatedBy = GetUserFullName();
                await _unitOfWork.FilprideSupplier.AddAsync(model, cancellationToken);
                await _unitOfWork.SaveAsync(cancellationToken);
                await _cacheService.RemoveAsync("coa", cancellationToken);

                #region -- Audit Trail Recording --

                FilprideAuditTrail auditTrailBook = new(model.CreatedBy!,
                    $"Create new Supplier #{model.SupplierCode}", "Supplier");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail Recording --

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Supplier created successfully";
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create supplier master file. Created by: {UserName}", _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = $"Error: '{ex.Message}'";
                return View(model);
            }
        }

        [HttpPost]
        public async Task<IActionResult> GetSuppliersList([FromForm] DataTablesParameters parameters, CancellationToken cancellationToken)
        {
            try
            {
                var queried = _unitOfWork.FilprideSupplier
                    .GetAllQuery();

                var totalRecords = await queried.CountAsync(cancellationToken);

                // Global search
                if (!string.IsNullOrEmpty(parameters.Search.Value))
                {
                    var searchValue = parameters.Search.Value.ToLower();

                    queried = queried
                    .Where(s =>
                        s.SupplierCode!.ToLower().Contains(searchValue) ||
                        s.SupplierName.ToLower().Contains(searchValue) ||
                        s.SupplierAddress.ToLower().Contains(searchValue) ||
                        s.SupplierTin.ToLower().Contains(searchValue) ||
                        s.SupplierTerms.ToLower().Contains(searchValue) ||
                        s.Category.ToLower().Contains(searchValue)
                        );
                }

                // Sorting
                if (parameters.Order?.Count > 0)
                {
                    var orderColumn = parameters.Order[0];
                    var columnName = parameters.Columns[orderColumn.Column].Data;
                    var sortDirection = orderColumn.Dir.ToLower() == "asc" ? "ascending" : "descending";

                    queried = queried
                        .OrderBy($"{columnName} {sortDirection}") ;
                }

                var totalFilteredRecords = await queried.CountAsync(cancellationToken);
                var pagedData = await queried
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
                _logger.LogError(ex, "Failed to get suppliers.");
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        [HttpGet]
        public async Task<IActionResult> Edit(int? id, CancellationToken cancellationToken)
        {
            if (id == null || id == 0)
            {
                return NotFound();
            }

            var supplier = await _unitOfWork.FilprideSupplier.GetAsync(c => c.SupplierId == id, cancellationToken);

            if (supplier == null)
            {
                return NotFound();
            }

            await PopulateSupplierFormListsAsync(supplier, cancellationToken);
            return View(supplier);
        }

        [HttpGet]
        public async Task<IActionResult> DownloadProofOfRegistration(int id, CancellationToken cancellationToken)
        {
            var supplier = await _unitOfWork.FilprideSupplier.GetAsync(c => c.SupplierId == id, cancellationToken);
            if (supplier == null || string.IsNullOrWhiteSpace(supplier.ProofOfRegistrationFileName))
            {
                return NotFound();
            }

            return Redirect(await _cloudStorageService.GetSignedUrlAsync(supplier.ProofOfRegistrationFileName));
        }

        [HttpGet]
        public async Task<IActionResult> DownloadProofOfExemption(int id, CancellationToken cancellationToken)
        {
            var supplier = await _unitOfWork.FilprideSupplier.GetAsync(c => c.SupplierId == id, cancellationToken);
            if (supplier == null || string.IsNullOrWhiteSpace(supplier.ProofOfExemptionFileName))
            {
                return NotFound();
            }

            return Redirect(await _cloudStorageService.GetSignedUrlAsync(supplier.ProofOfExemptionFileName));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(FilprideSupplier model, IFormFile? registration, IFormFile? document, CancellationToken cancellationToken)
        {
            await PopulateSupplierFormListsAsync(model, cancellationToken);
            ApplyEmployeeCategoryRules(model);
            ApplyWithholdingTaxRules(model);

            if (!ModelState.IsValid)
            {
                return View(model);
            }

            var existingSupplier = await _unitOfWork.FilprideSupplier
                .GetAsync(s => s.SupplierId == model.SupplierId, cancellationToken);
            if (existingSupplier == null)
            {
                return NotFound();
            }

            model.ProofOfRegistrationFileName = existingSupplier.ProofOfRegistrationFileName;
            model.ProofOfRegistrationFilePath = existingSupplier.ProofOfRegistrationFilePath;
            model.ProofOfExemptionFileName = existingSupplier.ProofOfExemptionFileName;
            model.ProofOfExemptionFilePath = existingSupplier.ProofOfExemptionFilePath;

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var filesToDelete = new List<string>();
                var deletionFailed = false;
                if (registration != null && registration.Length > 0)
                {
                    if (!string.IsNullOrWhiteSpace(existingSupplier.ProofOfRegistrationFileName))
                    {
                        filesToDelete.Add(existingSupplier.ProofOfRegistrationFileName);
                    }

                    model.ProofOfRegistrationFileName = GenerateFileNameToSave(registration.FileName);
                    model.ProofOfRegistrationFilePath = await _cloudStorageService.UploadFileAsync(registration, model.ProofOfRegistrationFileName!);
                }

                if (document != null && document.Length > 0)
                {
                    if (!string.IsNullOrWhiteSpace(existingSupplier.ProofOfExemptionFileName))
                    {
                        filesToDelete.Add(existingSupplier.ProofOfExemptionFileName);
                    }

                    model.ProofOfExemptionFileName = GenerateFileNameToSave(document.FileName);
                    model.ProofOfExemptionFilePath = await _cloudStorageService.UploadFileAsync(document, model.ProofOfExemptionFileName!);
                }

                model.EditedBy = GetUserFullName();
                await _unitOfWork.FilprideSupplier.UpdateAsync(model, cancellationToken);
                await _cacheService.RemoveAsync("coa", cancellationToken);

                #region -- Audit Trail Recording --

                FilprideAuditTrail auditTrailBook = new (GetUserFullName(),
                    $"Edited Supplier #{model.SupplierCode}", "Supplier");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion -- Audit Trail Recording --

                await transaction.CommitAsync(cancellationToken);

                foreach (var fileName in filesToDelete)
                {
                    try
                    {
                        await _cloudStorageService.DeleteFileAsync(fileName);
                    }
                    catch (Exception deletionException)
                    {
                        deletionFailed = true;
                        _logger.LogError(deletionException, "Failed to delete the previous supplier document: {FileName}", fileName);
                        TempData["error"] = "Supplier updated, but a previous document could not be deleted.";
                    }
                }

                if (!deletionFailed)
                {
                    TempData["success"] = "Supplier updated successfully";
                }
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to edit supplier master file. Edited by: {UserName}", _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = $"Error: '{ex.Message}'";
                return View(model);
            }
        }

        [HttpGet]
        public async Task<IActionResult> Activate(int? id, CancellationToken cancellationToken)
        {
            if (id == null || id == 0)
            {
                return NotFound();
            }

            var supplier = await _unitOfWork.FilprideSupplier.GetAsync(c => c.SupplierId == id, cancellationToken);

            if (supplier == null)
            {
                return NotFound();
            }

            supplier.PaymentTerms = await _unitOfWork.FilprideTerms.GetFilprideTermsListAsyncByCode(cancellationToken);

            return View(supplier);
        }

        [HttpPost, ActionName("Activate")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ActivatePost(int? id, CancellationToken cancellationToken)
        {
            if (id == null || id == 0)
            {
                return NotFound();
            }

            var supplier = await _unitOfWork.FilprideSupplier.GetAsync(c => c.SupplierId == id, cancellationToken);

            if (supplier == null)
            {
                return NotFound();
            }

            supplier.PaymentTerms = await _unitOfWork.FilprideTerms.GetFilprideTermsListAsyncByCode(cancellationToken);

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                supplier.IsActive = true;
                await _unitOfWork.SaveAsync(cancellationToken);
                await _cacheService.RemoveAsync("coa", cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new(GetUserFullName(),
                    $"Activated Supplier #{supplier.SupplierCode}", "Supplier");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Supplier activated successfully";
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to activate supplier master file. Activated by: {UserName}", _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Activate), new { id = id });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Deactivate(int? id, CancellationToken cancellationToken)
        {
            if (id == null || id == 0)
            {
                return NotFound();
            }

            var supplier = await _unitOfWork.FilprideSupplier
                .GetAsync(c => c.SupplierId == id, cancellationToken);

            if (supplier == null)
            {
                return NotFound();
            }

            supplier.PaymentTerms = await _unitOfWork.FilprideTerms.GetFilprideTermsListAsyncByCode(cancellationToken);

            return View(supplier);
        }

        [HttpPost, ActionName("Deactivate")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeactivatePost(int? id, CancellationToken cancellationToken)
        {
            if (id == null || id == 0)
            {
                return NotFound();
            }

            var supplier = await _unitOfWork.FilprideSupplier.GetAsync(c => c.SupplierId == id, cancellationToken);

            if (supplier == null)
            {
                return NotFound();
            }

            supplier.PaymentTerms = await _unitOfWork.FilprideTerms.GetFilprideTermsListAsyncByCode(cancellationToken);

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                supplier.IsActive = false;
                await _unitOfWork.SaveAsync(cancellationToken);
                await _cacheService.RemoveAsync("coa", cancellationToken);

                #region --Audit Trail Recording

                FilprideAuditTrail auditTrailBook = new (GetUserFullName(),
                    $"Deactivated Supplier #{supplier.SupplierCode}", "Supplier");
                await _unitOfWork.FilprideAuditTrail.AddAsync(auditTrailBook, cancellationToken);

                #endregion --Audit Trail Recording

                await transaction.CommitAsync(cancellationToken);
                TempData["success"] = "Supplier deactivated successfully";
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to deactivate supplier master file. Deactivated by: {UserName}", _userManager.GetUserName(User));
                await transaction.RollbackAsync(cancellationToken);
                TempData["error"] = ex.Message;
                return RedirectToAction(nameof(Deactivate), new { id = id });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GetSupplierList(
            [FromForm] DataTablesParameters parameters,
            DateTime? dateFrom,
            DateTime? dateTo,
            CancellationToken cancellationToken)
        {
            try
            {
                var suppliers = await _unitOfWork.FilprideSupplier
                    .GetAllAsync(null, cancellationToken);

                // Apply date range filter if provided (using CreatedDate)
                if (dateFrom.HasValue)
                {
                    suppliers = suppliers
                        .Where(s => s.CreatedDate >= dateFrom.Value)
                        .ToList();
                }

                if (dateTo.HasValue)
                {
                    // Add one day to include the entire end date
                    var dateToInclusive = dateTo.Value.AddDays(1);
                    suppliers = suppliers
                        .Where(s => s.CreatedDate < dateToInclusive)
                        .ToList();
                }

                // Apply search filter if provided
                if (!string.IsNullOrEmpty(parameters.Search.Value))
                {
            var searchValue = parameters.Search.Value.ToLower();

            suppliers = suppliers
                .Where(s =>
                    (s.SupplierCode != null && s.SupplierCode.ToLower().Contains(searchValue)) ||
                    (s.SupplierName != null && s.SupplierName.ToLower().Contains(searchValue)) ||
                    (s.SupplierAddress != null && s.SupplierAddress.ToLower().Contains(searchValue)) ||
                    (s.SupplierTin != null && s.SupplierTin.ToLower().Contains(searchValue)) ||
                    (s.SupplierTerms != null && s.SupplierTerms.ToLower().Contains(searchValue)) ||
                    (s.VatType != null && s.VatType.ToLower().Contains(searchValue)) ||
                    (s.Category != null && s.Category.ToLower().Contains(searchValue)) ||
                    s.CreatedDate.ToString("MMM dd, yyyy").ToLower().Contains(searchValue)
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
                { "supplierCode", "SupplierCode" },
                { "supplierName", "SupplierName" },
                { "supplierAddress", "SupplierAddress" },
                { "supplierTin", "SupplierTin" },
                { "supplierTerms", "SupplierTerms" },
                { "vatType", "VatType" },
                { "category", "Category" },
                { "createdDate", "CreatedDate" }
            };

            // Get the actual property name
            var actualColumnName = columnMapping.ContainsKey(columnName)
                ? columnMapping[columnName]
                : columnName;

            suppliers = suppliers
                .AsQueryable()
                .OrderBy($"{actualColumnName} {sortDirection}")
                .ToList();
        }

        var totalRecords = suppliers.Count();

        // Apply pagination - HANDLE -1 FOR "ALL"
        IEnumerable<FilprideSupplier> pagedSuppliers;

        if (parameters.Length == -1)
        {
            // "All" selected - return all records
            pagedSuppliers = suppliers;
        }
        else
        {
            // Normal pagination
            pagedSuppliers = suppliers
                .Skip(parameters.Start)
                .Take(parameters.Length);
        }

        var pagedData = pagedSuppliers
            .Select(x => new
            {
                x.SupplierId,
                x.SupplierCode,
                x.SupplierName,
                x.SupplierAddress,
                x.SupplierTin,
                x.SupplierTerms,
                x.VatType,
                x.Category,
                x.CreatedDate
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
        _logger.LogError(ex, "Failed to get suppliers. Error: {ErrorMessage}, Stack: {StackTrace}.",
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

            // Retrieve the selected invoices from the database
            var selectedList = await _dbContext.FilprideSuppliers
                .Where(supp => recordIds.Contains(supp.SupplierId))
                .OrderBy(supp => supp.SupplierCode)
                .ToListAsync();

            // Create the Excel package
            using var package = new ExcelPackage();
            // Add a new worksheet to the Excel package
            var worksheet = package.Workbook.Worksheets.Add("Supplier");

            worksheet.Cells["A1"].Value = "Name";
            worksheet.Cells["B1"].Value = "Address";
            worksheet.Cells["C1"].Value = "ZipCode";
            worksheet.Cells["D1"].Value = "TinNo";
            worksheet.Cells["E1"].Value = "Terms";
            worksheet.Cells["F1"].Value = "VatType";
            worksheet.Cells["G1"].Value = "TaxType";
            worksheet.Cells["H1"].Value = "ProofOfRegistrationFilePath";
            worksheet.Cells["I1"].Value = "ReasonOfExemption";
            worksheet.Cells["J1"].Value = "Validity";
            worksheet.Cells["K1"].Value = "ValidityDate";
            worksheet.Cells["L1"].Value = "ProofOfExemptionFilePath";
            worksheet.Cells["M1"].Value = "CreatedBy";
            worksheet.Cells["N1"].Value = "CreatedDate";
            worksheet.Cells["O1"].Value = "Branch";
            worksheet.Cells["P1"].Value = "Category";
            worksheet.Cells["Q1"].Value = "TradeName";
            worksheet.Cells["R1"].Value = "DefaultExpenseNumber";
            worksheet.Cells["S1"].Value = "WithholdingTaxPercent";
            worksheet.Cells["T1"].Value = "WithholdingTaxTitle";
            worksheet.Cells["U1"].Value = "OriginalSupplierId";
            worksheet.Cells["V1"].Value = "EditedBy";
            worksheet.Cells["W1"].Value = "EditedDate";

            int row = 2;

            foreach (var item in selectedList)
            {
                worksheet.Cells[row, 1].Value = item.SupplierName;
                worksheet.Cells[row, 2].Value = item.SupplierAddress;
                worksheet.Cells[row, 3].Value = item.ZipCode;
                worksheet.Cells[row, 4].Value = item.SupplierTin;
                worksheet.Cells[row, 5].Value = item.SupplierTerms;
                worksheet.Cells[row, 6].Value = item.VatType;
                worksheet.Cells[row, 7].Value = item.TaxType;
                worksheet.Cells[row, 8].Value = item.ProofOfRegistrationFilePath;
                worksheet.Cells[row, 9].Value = item.ReasonOfExemption;
                worksheet.Cells[row, 10].Value = item.Validity;
                worksheet.Cells[row, 11].Value = item.ValidityDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                worksheet.Cells[row, 12].Value = item.ProofOfExemptionFilePath;
                worksheet.Cells[row, 13].Value = item.CreatedBy;
                worksheet.Cells[row, 14].Value = item.CreatedDate.ToString("yyyy-MM-dd HH:mm:ss.ffffff");
                worksheet.Cells[row, 15].Value = item.Branch;
                worksheet.Cells[row, 16].Value = item.Category;
                worksheet.Cells[row, 17].Value = item.TradeName;
                worksheet.Cells[row, 18].Value = item.DefaultExpenseNumber;
                worksheet.Cells[row, 19].Value = item.WithholdingTaxPercent;
                worksheet.Cells[row, 20].Value = item.WithholdingTaxTitle;
                worksheet.Cells[row, 21].Value = item.SupplierId;
                worksheet.Cells[row, 22].Value = item.EditedBy;
                worksheet.Cells[row, 23].Value = item.EditedDate?.ToString("yyyy-MM-dd HH:mm:ss.ffffff") ?? null;

                row++;
            }

            // Convert the Excel package to a byte array
            var excelBytes = await package.GetAsByteArrayAsync();

            return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"SupplierList_IBS_{DateTimeHelper.GetCurrentPhilippineTime():yyyyddMMHHmmss}.xlsx");
        }

        #endregion -- export xlsx record --

        [HttpGet]
        public IActionResult GetAllSupplierIds()
        {
            var supplierIds = _dbContext.FilprideSuppliers
                 .Select(s => s.SupplierId)
                 .ToList();

            return Json(supplierIds);
        }
    }
}
