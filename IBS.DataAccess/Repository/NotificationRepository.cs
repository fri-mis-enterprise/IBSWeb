using IBS.DataAccess.Data;
using IBS.DataAccess.Repository.IRepository;
using IBS.Models;
using IBS.Utility.Helpers;
using Microsoft.EntityFrameworkCore;

namespace IBS.DataAccess.Repository
{
    public class NotificationRepository : INotificationRepository
    {
        private readonly ApplicationDbContext _db;

        public NotificationRepository(ApplicationDbContext db)
        {
            _db = db;
        }

        public async Task AddNotificationAsync(string userId, string message)
        {
            var notification = new Notification
            {
                Message = message,
                CreatedDate = DateTimeHelper.GetCurrentPhilippineTime()
            };

            await _db.Notifications.AddAsync(notification);
            await _db.SaveChangesAsync();

            var userNotification = new UserNotification
            {
                UserId = userId,
                NotificationId = notification.NotificationId,
                IsRead = false
            };

            await _db.UserNotifications.AddAsync(userNotification);
            await _db.SaveChangesAsync();
        }

        public async Task AddNotificationToMultipleUsersAsync(List<string> userIds, string message)
        {
            var notification = new Notification
            {
                Message = message,
                CreatedDate = DateTimeHelper.GetCurrentPhilippineTime()
            };

            await _db.Notifications.AddAsync(notification);
            await _db.SaveChangesAsync();

            var userNotifications = userIds.Select(userId => new UserNotification
            {
                UserId = userId,
                NotificationId = notification.NotificationId,
                IsRead = false
            }).ToList();

            await _db.UserNotifications.AddRangeAsync(userNotifications);
            await _db.SaveChangesAsync();
        }

        public async Task NotifyApproversAsync(string role, string document, CancellationToken cancellationToken = default)
        {
            var approverIds = await _db.ApplicationUsers
                .Where(u => u.IsActive && _db.UserRoles.Any(ur => ur.UserId == u.Id
                    && _db.Roles.Any(r => r.Id == ur.RoleId && r.Name == role)))
                .Select(u => u.Id)
                .ToListAsync(cancellationToken);

            if (approverIds.Count == 0)
            {
                return;
            }

            await AddNotificationToMultipleUsersAsync(approverIds, $"{document} is waiting for your approval.");
        }

        public async Task<bool> ArchiveAsync(Guid userNotificationId, string userId)
        {
            var archived = await _db.UserNotifications
                .Where(n => n.UserNotificationId == userNotificationId && n.UserId == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(n => n.IsArchived, true));
            return archived > 0;
        }

        public async Task<int> GetUnreadNotificationCountAsync(string userId)
        {
            return await _db.UserNotifications.CountAsync(n => n.UserId == userId && !n.IsRead && !n.IsArchived);
        }

        public async Task<List<UserNotification>> GetUserNotificationsAsync(string userId)
        {
            return await _db.UserNotifications
                .Include(un => un.Notification)
                .Where(un => un.UserId == userId && !un.IsArchived)
                .OrderByDescending(un => un.Notification.CreatedDate)
                .ToListAsync();
        }

        public async Task<bool> MarkAsReadAsync(Guid userNotificationId, string userId)
        {
            var userNotification = await _db.UserNotifications
                .FirstOrDefaultAsync(n => n.UserNotificationId == userNotificationId && n.UserId == userId && !n.IsArchived);
            if (userNotification == null)
            {
                return false;
            }

            userNotification.IsRead = true;
            await _db.SaveChangesAsync();
            return true;
        }

        public async Task<bool> MarkAsUnreadAsync(Guid userNotificationId, string userId)
        {
            var userNotification = await _db.UserNotifications
                .FirstOrDefaultAsync(n => n.UserNotificationId == userNotificationId && n.UserId == userId && !n.IsArchived);
            if (userNotification == null)
            {
                return false;
            }

            userNotification.IsRead = false;
            await _db.SaveChangesAsync();
            return true;
        }

        public async Task MarkAllAsReadAsync(string userId, CancellationToken cancellation = default)
        {
            await _db.UserNotifications
                .Where(n => n.UserId == userId && !n.IsRead)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(n => n.IsRead, true), cancellation);
        }

        public async Task ArchiveAllAsync(string userId, CancellationToken cancellation = default)
        {
            await _db.UserNotifications
                .Where(n => n.UserId == userId && !n.IsArchived)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(n => n.IsArchived, true), cancellation);
        }
    }
}
