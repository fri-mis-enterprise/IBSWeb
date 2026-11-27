using System.Security.Claims;
using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models;
using IBS.Models.Enums;
using IBS.Models.Filpride.Books;
using IBS.Models.Filpride.ViewModels;
using IBS.Services;
using IBS.Utility.Helpers;
using IBSWeb.Hubs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace IBSWeb.Areas.Filpride.Controllers
{
    [Area(nameof(Filpride))]
    [Authorize(Roles = "Admin")]
    public class PostedPeriodController : Controller
    {
        private readonly ApplicationDbContext _dbContext;

        private readonly UserManager<ApplicationUser> _userManager;

        private readonly ILogger<PostedPeriodController> _logger;

        private readonly ICacheService _cacheService;

        private readonly IUnitOfWork _unitOfWork;

        private readonly IHubContext<NotificationHub> _hubContext;

        public PostedPeriodController(ApplicationDbContext dbContext,
            UserManager<ApplicationUser> userManager,
            ILogger<PostedPeriodController> logger,
            ICacheService cacheService,
            IUnitOfWork unitOfWork,
            IHubContext<NotificationHub> hubContext)
        {
            _dbContext = dbContext;
            _userManager = userManager;
            _logger = logger;
            _cacheService = cacheService;
            _unitOfWork = unitOfWork;
            _hubContext = hubContext;
        }

        private string GetUserFullName()
        {
            return User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.GivenName)?.Value
                   ?? User.Identity?.Name!;
        }

        public async Task<IActionResult> Index()
        {
            var viewModel = new PostedPeriodViewModel
            {
                AvailableModules = await GetAvailableModulesAsync(),
                PostedPeriods = await GetPostedPeriodsAsync()
            };

            return View(viewModel);
        }

        private async Task<List<ModuleSelectItem>> GetAvailableModulesAsync()
        {
            var currentMonth = DateTime.Now.Month;
            var currentYear = DateTime.Now.Year;

            // Get all modules
            var allModules = Enum.GetNames(typeof(Module)).ToList();

            // Get already posted modules for current period
            var postedModules = await _dbContext.PostedPeriods
                .Where(p => p.Month == currentMonth && p.Year == currentYear)
                .Select(p => p.Module)
                .ToListAsync();

            return allModules
                .Where(module => !postedModules.Contains(module))
                .Select(module => new ModuleSelectItem { Value = module, Text = module })
                .ToList();
        }

        private async Task<List<PostedPeriod>> GetPostedPeriodsAsync()
        {
            return await _dbContext.PostedPeriods
                .OrderByDescending(p => p.Year)
                .ThenByDescending(p => p.Month)
                .ThenBy(p => p.Module)
                .ToListAsync();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> PostPeriod(PostPeriodRequest request, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = "Please correct the validation errors.";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                var userId = User.Identity!.Name!;
                var postedPeriods = new List<PostedPeriod>();

                foreach (var module in request.SelectedModules)
                {
                    // Check if period already exists
                    var existingPeriod = await _dbContext.PostedPeriods
                        .FirstOrDefaultAsync(p => p.Module == module &&
                                           p.Month == request.Month &&
                                           p.Year == request.Year, cancellationToken);

                    if (existingPeriod != null)
                    {
                        TempData["ErrorMessage"] = $"Period for {module} in {request.Month}/{request.Year} is already posted.";
                        return RedirectToAction(nameof(Index));
                    }

                    var postedPeriod = new PostedPeriod
                    {
                        Module = module,
                        Month = request.Month,
                        Year = request.Year,
                        IsPosted = true,
                        PostedOn = DateTimeHelper.GetCurrentPhilippineTime(),
                        PostedBy = userId
                    };

                    postedPeriods.Add(postedPeriod);
                }

                await _dbContext.PostedPeriods.AddRangeAsync(postedPeriods,  cancellationToken);

                var modulesPosted = string.Join(", ", postedPeriods.Select(p => p.Module));

                FilprideAuditTrail auditTrailBook = new(
                    GetUserFullName(),
                    $"Posted the following modules: {modulesPosted} for {request.Month}/{request.Year}",
                    "Posted Period");

                await _dbContext.FilprideAuditTrails.AddAsync(auditTrailBook, cancellationToken);

                await _dbContext.SaveChangesAsync(cancellationToken);

                await NotifyAdminAsync(
                    $"{GetUserFullName()} posted {modulesPosted} for {request.Month:00}/{request.Year}.",
                    cancellationToken);

                await _cacheService.RemoveAsync("coa", cancellationToken);

                TempData["SuccessMessage"] = $"Successfully posted {postedPeriods.Count} module(s) for period {request.Month}/{request.Year}.";
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error posting periods: {ex.Message}";
                _logger.LogError(ex, ex.Message);
                return RedirectToAction(nameof(Index));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UnpostPeriods(List<int> selectedPeriodIds, CancellationToken cancellationToken)
        {
            var periodIds = selectedPeriodIds
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            if (periodIds.Count == 0)
            {
                TempData["ErrorMessage"] = "Select at least one posted period to unpost.";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                var postedPeriods = await _dbContext.PostedPeriods
                    .Where(period => periodIds.Contains(period.Id))
                    .ToListAsync(cancellationToken);

                if (postedPeriods.Count != periodIds.Count)
                {
                    TempData["ErrorMessage"] = "One or more selected posted periods no longer exist. Refresh the page and try again.";
                    return RedirectToAction(nameof(Index));
                }

                var modules = string.Join(", ", postedPeriods
                    .OrderBy(period => period.Year)
                    .ThenBy(period => period.Month)
                    .ThenBy(period => period.Module)
                    .Select(period => $"{period.Module} for {period.Month}/{period.Year}"));

                FilprideAuditTrail auditTrailBook = new(
                    GetUserFullName(),
                    $"Unposted the following modules: {modules}",
                    "Posted Period");

                await _dbContext.FilprideAuditTrails.AddAsync(auditTrailBook, cancellationToken);
                _dbContext.PostedPeriods.RemoveRange(postedPeriods);
                await _dbContext.SaveChangesAsync(cancellationToken);

                await NotifyAdminAsync($"{GetUserFullName()} unposted {modules}.", cancellationToken);

                await _cacheService.RemoveAsync("coa", cancellationToken);

                TempData["SuccessMessage"] = $"Successfully unposted {postedPeriods.Count} period(s).";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error unposting periods: {ex.Message}";
                _logger.LogError(ex, "Failed to unpost selected periods");
            }

            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public async Task<JsonResult> GetAvailableModules(int month, int year)
        {
            try
            {
                // Get all modules
                var allModules = Enum.GetNames(typeof(Module)).ToList();

                // Get already posted modules for specified period
                var postedModules = await _dbContext.PostedPeriods
                    .Where(p => p.Month == month && p.Year == year)
                    .Select(p => p.Module)
                    .ToListAsync();

                var availableModules = allModules
                    .Where(module => !postedModules.Contains(module))
                    .Select(module => new { value = module, text = module })
                    .ToList();

                return Json(availableModules);
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message });
            }
        }

        private async Task NotifyAdminAsync(string message, CancellationToken cancellationToken)
        {
            try
            {
                var adminName = "azh";
                var recipient = await _userManager.FindByNameAsync(adminName);

                if (recipient == null || !recipient.IsActive)
                {
                    _logger.LogWarning("Posting activity notification recipient {AdminName} was not found or is inactive", adminName);
                    return;
                }

                await _unitOfWork.Notifications.AddNotificationAsync(recipient.Id, message);

                var connectionIds = await _dbContext.HubConnections
                    .Where(connection => connection.UserName == recipient.UserName)
                    .Select(connection => connection.ConnectionId)
                    .ToListAsync(cancellationToken);

                foreach (var connectionId in connectionIds)
                {
                    await _hubContext.Clients.Client(connectionId)
                        .SendAsync("ReceivedNotification", "You have a new message.", cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to deliver posting activity notification to azh");
            }
        }
    }
}
