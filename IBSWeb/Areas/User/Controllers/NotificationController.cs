using IBS.DataAccess.Repository.IRepository;
using IBS.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace IBSWeb.Areas.User.Controllers
{
    [Area("User")]
    [Authorize]
    public class NotificationController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;

        private readonly UserManager<ApplicationUser> _userManager;

        public NotificationController(IUnitOfWork unitOfWork, UserManager<ApplicationUser> userManager)
        {
            _unitOfWork = unitOfWork;
            _userManager = userManager;
        }

        public async Task<IActionResult> Index()
        {
            var notifications = await _unitOfWork.Notifications.GetUserNotificationsAsync(_userManager.GetUserId(User)!);
            return View(notifications);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkAsRead(Guid userNotificationId)
        {
            var userId = _userManager.GetUserId(User);
            if (userId == null || !await _unitOfWork.Notifications.MarkAsReadAsync(userNotificationId, userId))
            {
                return NotFound();
            }

            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Ok();
            }

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkAsUnread(Guid userNotificationId)
        {
            var userId = _userManager.GetUserId(User);
            if (userId == null || !await _unitOfWork.Notifications.MarkAsUnreadAsync(userNotificationId, userId))
            {
                return NotFound();
            }

            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public async Task<IActionResult> GetNotificationCount()
        {
            var userId = _userManager.GetUserId(User);

            if (userId == null)
            {
                return Json(0);
            }

            var count = await _unitOfWork.Notifications.GetUnreadNotificationCountAsync(userId);

            return Json(count);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Archive(Guid userNotificationId)
        {
            var userId = _userManager.GetUserId(User);
            if (userId == null || !await _unitOfWork.Notifications.ArchiveAsync(userNotificationId, userId))
            {
                return NotFound();
            }

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkAllAsRead(CancellationToken cancellation)
        {
            var userId = _userManager.GetUserId(User);

            if (userId == null)
            {
                return BadRequest();
            }

            await _unitOfWork.Notifications.MarkAllAsReadAsync(userId, cancellation);
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ArchiveAll(CancellationToken cancellation)
        {
            var userId = _userManager.GetUserId(User);

            if (userId == null)
            {
                return BadRequest();
            }

            await _unitOfWork.Notifications.ArchiveAllAsync(userId, cancellation);
            return RedirectToAction(nameof(Index));
        }
    }
}
