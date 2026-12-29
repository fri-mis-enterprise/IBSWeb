using IBS.DataAccess.Repository.IRepository;
using IBS.Models;
using IBS.Models.Filpride.Books;
using IBS.Utility.Constants;
using IBS.Utility.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace IBSWeb.Areas.Admin.Controllers
{
    [Area(nameof(Admin))]
    [Authorize(Roles = "Admin")]
    public class AuditTrailController : Controller
    {
        private const int MaxPageSize = 100;

        private readonly IUnitOfWork _unitOfWork;

        public AuditTrailController(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        [HttpGet]
        public async Task<IActionResult> Index(CancellationToken cancellationToken)
        {
            var documentTypes = await _unitOfWork.FilprideAuditTrail
                .GetAllQuery()
                .Select(a => a.DocumentType)
                .Distinct()
                .ToListAsync(cancellationToken);

            ViewBag.Today = DateOnly.FromDateTime(DateTimeHelper.GetCurrentPhilippineTime());

            return View(documentTypes.Order().DistinctBy(t => t.ToLower()).ToList());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GetAuditTrails(
            [FromForm] DataTablesParameters parameters,
            DateOnly? dateFrom,
            DateOnly? dateTo,
            string? documentType,
            CancellationToken cancellationToken)
        {
            var auditTrails = _unitOfWork.FilprideAuditTrail
                .GetAllQuery()
                .Matching(dateFrom, dateTo, documentType, parameters.Search.Value);

            var totalRecords = await auditTrails.CountAsync(cancellationToken);
            var pagedData = await auditTrails
                .OrderByDescending(a => a.Date)
                .ThenBy(a => a.Id)
                .Skip(Math.Max(parameters.Start, 0))
                .Take(Math.Clamp(parameters.Length, 1, MaxPageSize))
                .ToListAsync(cancellationToken);

            return Json(new
            {
                draw = parameters.Draw,
                recordsTotal = totalRecords,
                recordsFiltered = totalRecords,
                data = pagedData.Select(a => new
                {
                    date = a.Date.ToString($"{SD.Date_Format} hh:mm:ss tt"),
                    a.Username,
                    a.DocumentType,
                    a.Activity
                })
            });
        }
    }
}
