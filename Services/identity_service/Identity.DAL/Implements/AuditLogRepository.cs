using Identity.DAL.Interfaces;
using Identity.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Identity.DAL.Implements;

public sealed class AuditLogRepository(IdentityDbContext context) : IAuditLogRepository
{
    public async Task<(List<AuditLog> Items, int Total)> GetAllAsync(int page, int pageSize, Guid? userId, CancellationToken ct, Identity.Common.DTOs.AuditLogFilter? filter = null)
    {
        var query = context.AuditLogs.AsNoTracking();
        if (userId.HasValue)
        {
            query = query.Where(item => item.UserId == userId.Value);
        }

        var search = filter?.Search?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            query = query.Where(item => item.User != null && (item.User.FullName.Contains(search)
                || item.User.UserName.Contains(search) || item.User.Email.Contains(search)));
        }

        if (!string.IsNullOrWhiteSpace(filter?.Action))
        {
            query = query.Where(item => item.Action == filter.Action.Trim());
        }

        if (filter?.FromUtc is { } from)
        {
            query = query.Where(item => item.CreatedAt >= from);
        }

        if (filter?.ToUtc is { } to)
        {
            query = query.Where(item => item.CreatedAt <= to);
        }

        if (filter?.RestaurantId.HasValue == true)
        {
            query = query.Where(item => item.User != null && item.User.RestaurantId == filter.RestaurantId.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query.Include(item => item.User)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.AuditLogId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetTargetNamesAsync(
        IReadOnlyCollection<AuditLog> logs, Guid? restaurantId, CancellationToken ct)
    {
        var targets = logs.Where(log => Guid.TryParse(log.EntityId, out _))
            .Select(log => (log.AuditLogId, log.EntityName, Id: Guid.Parse(log.EntityId)))
            .ToList();
        var names = new Dictionary<Guid, string>();
        var scopedUsers = context.Users.AsNoTracking()
            .Where(user => !restaurantId.HasValue || user.RestaurantId == restaurantId);
        var userIds = targets.Where(target => target.EntityName == "User").Select(target => target.Id).Distinct().ToArray();
        if (userIds.Length > 0)
        {
            var users = await scopedUsers.Where(user => userIds.Contains(user.UserId))
                .ToDictionaryAsync(user => user.UserId,
                    user => string.IsNullOrWhiteSpace(user.FullName) ? user.UserName : user.FullName, ct);
            AddNames("User", users);
        }

        var sessionIds = targets.Where(target => target.EntityName == "UserSession").Select(target => target.Id).Distinct().ToArray();
        if (sessionIds.Length > 0)
        {
            var sessions = await context.UserSessions.AsNoTracking()
                .Where(session => sessionIds.Contains(session.UserSessionId))
                .Join(scopedUsers, session => session.UserId, user => user.UserId,
                    (session, user) => new { session.UserSessionId, user.FullName, user.UserName })
                .ToDictionaryAsync(session => session.UserSessionId,
                    session => string.IsNullOrWhiteSpace(session.FullName) ? session.UserName : session.FullName, ct);
            AddNames("UserSession", sessions);
        }

        var announcementIds = targets.Where(target => target.EntityName == "Announcement").Select(target => target.Id).Distinct().ToArray();
        if (announcementIds.Length > 0)
        {
            var announcements = await context.Announcements.AsNoTracking()
                .Where(announcement => announcementIds.Contains(announcement.AnnouncementId)
                    && (!restaurantId.HasValue || announcement.RestaurantId == restaurantId))
                .ToDictionaryAsync(announcement => announcement.AnnouncementId, announcement => announcement.Title, ct);
            AddNames("Announcement", announcements);
        }

        return names;

        void AddNames(string entityName, Dictionary<Guid, string> candidates)
        {
            foreach (var target in targets.Where(target => target.EntityName == entityName))
            {
                if (candidates.TryGetValue(target.Id, out var name) && !string.IsNullOrWhiteSpace(name))
                {
                    names[target.AuditLogId] = name.Trim();
                }
            }
        }
    }
}
