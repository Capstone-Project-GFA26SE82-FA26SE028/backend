using Shared.Persistence.Repositories;
using Identity.DAL.Interfaces;
using Identity.Domain.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Identity.DAL.Implements
{
    public class UserRepository : GenericRepository<User, IdentityDbContext>, IUserRepository
    {
        public UserRepository(IdentityDbContext context) : base(context)
        {
        }

        public async Task<bool> CreateCustomerAsync(User user, CancellationToken ct)
        {
            if (!await _context.Roles.AnyAsync(role => role.RoleId == "customer", ct))
            {
                throw new InvalidOperationException("Configure the customer role before registration.");
            }

            if (await LoginExistsAsync(user.UserId, user.UserName, user.Email, ct))
            {
                return false;
            }

            user.RoleId = "customer";
            _context.Users.Add(user);
            _context.RecordAudit(user.UserId, "REGISTER_CUSTOMER", "User", user.UserId.ToString());
            return true;
        }

        public Task<bool> LoginExistsAsync(Guid exceptId, string name, string email, CancellationToken ct)
        {
            if (_context.Database.IsSqlServer())
            {
                // Both columns use the case-insensitive IdentityDb collation.
                return _context.Users.AnyAsync(u => u.UserId != exceptId
                    && (u.UserName == name || u.Email == email || u.UserName == email || u.Email == name), ct);
            }

            name = name.ToLowerInvariant();
            email = email.ToLowerInvariant();
            return _context.Users.AnyAsync(u => u.UserId != exceptId
                && (u.UserName.ToLower() == name || u.Email.ToLower() == email
                    || u.UserName.ToLower() == email || u.Email.ToLower() == name), ct);
        }

        public Task<User?> FindUserAsync(Guid id, CancellationToken ct)
        {
            return _context.Users.FirstOrDefaultAsync(u => u.UserId == id, ct);
        }

        public async Task<User?> ReloadUserAsync(Guid id, CancellationToken ct)
        {
            var user = await FindUserAsync(id, ct);
            if (user is null)
            {
                return null;
            }

            await _context.Entry(user).ReloadAsync(ct);
            return _context.Entry(user).State == EntityState.Detached ? null : user;
        }

        public async Task<bool> ChangePasswordAsync(Guid userId, string oldHash, string newHash, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var changed = await _context.Users
                .Where(user => user.UserId == userId && user.IsActive && user.PasswordHash == oldHash)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(user => user.PasswordHash, newHash)
                    .SetProperty(user => user.UpdatedAt, (DateTime?)now), ct);
            if (changed == 0)
            {
                return false;
            }

            var activeSessions = await _context.UserSessions.AsNoTracking()
                .Where(session => session.UserId == userId && session.RevokedAt == null)
                .ToListAsync(ct);
            await _context.UserSessions.Where(session => session.UserId == userId && session.RevokedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(session => session.RevokedAt, (DateTime?)now), ct);
            foreach (var session in activeSessions)
            {
                _context.RecordAudit(userId, "REVOKE_SESSION", "UserSession", session.UserSessionId.ToString(),
                    new { session.RevokedAt }, new { RevokedAt = now, Reason = "PASSWORD_CHANGED" });
            }

            _context.RecordAudit(userId, "CHANGE_PASSWORD", "User", userId.ToString());
            return true;
        }

        public async Task<(List<User> Items, int Total)> GetAllAsync(int page, int pageSize, string? search, CancellationToken ct, Identity.Common.DTOs.UserFilter? filter = null, Guid? restaurantId = null, string[]? staffRoles = null)
        {
            var query = _context.Users.AsNoTracking();
            if (restaurantId.HasValue)
            {
                var roles = staffRoles ?? [];
                query = query.Where(user => user.RestaurantId == restaurantId && roles.Contains(user.RoleId));
            }

            if (!string.IsNullOrEmpty(search))
            {
                query = query.Where(u => u.Email.Contains(search) || u.UserName.Contains(search) || u.FullName.Contains(search));
            }

            if (!string.IsNullOrWhiteSpace(filter?.RoleId))
            {
                query = query.Where(u => u.RoleId == filter.RoleId.Trim());
            }

            if (filter?.IsActive is { } active)
            {
                query = query.Where(u => u.IsActive == active);
            }

            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(u => u.CreatedAt).ThenByDescending(u => u.UserId)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            return (items, total);
        }


        public Task<List<User>> GetStaffProfilesAsync(Guid restaurantId, Guid[] ids, CancellationToken ct)
        {
            return _context.Users.AsNoTracking().Where(user => ids.Contains(user.UserId)
                && (user.RestaurantId == restaurantId || user.RestaurantId == null)
                && user.RoleId != "customer" && user.RoleId != "platform_admin").ToListAsync(ct);
        }

        public Task<User?> LockAsync(Guid userId, CancellationToken ct)
        {
            if (_context.Database.CurrentTransaction is null)
            {
                throw new InvalidOperationException("Cần giao dịch để khóa tài khoản.");
            }

            var query = _context.Database.IsSqlServer()
                ? _context.Users.FromSqlInterpolated($"SELECT * FROM dbo.[User] WITH (UPDLOCK, HOLDLOCK) WHERE UserId = {userId}")
                : _context.Users.Where(user => user.UserId == userId);
            return query.SingleOrDefaultAsync(ct);
        }

        public Task<bool> HasPendingTransferAsync(Guid userId, CancellationToken ct)
        {
            return _context.Set<StaffTransfer>().AnyAsync(item => item.UserId == userId && item.Status == "Pending", ct);
        }

        public async Task<User?> FindByEmailAsync(string email)
        {
            if (string.IsNullOrWhiteSpace(email))
            {
                return null;
            }

            var login = email.Trim();
            var users = _context.Users.Include(u => u.Role);
            var normalizedLogin = login.ToLowerInvariant();
            var matches = await (_context.Database.IsSqlServer()
                ? users.Where(u => u.Email == login || u.UserName == login)
                : users.Where(u => u.Email.ToLower() == normalizedLogin || u.UserName.ToLower() == normalizedLogin))
                .Take(2).ToListAsync();
            return matches.Count == 1 ? matches[0] : null;
        }

        public Task<List<User>> GetPendingProvisioningAsync(CancellationToken ct)
        {
            return _context.Users.AsNoTracking().Where(user => user.ProvisioningPending && user.RestaurantId.HasValue)
                .OrderBy(user => user.CreatedAt).Take(50).ToListAsync(ct);
        }

        public async Task<bool> CompleteProvisioningAsync(Guid userId, CancellationToken ct)
        {
            var changed = await _context.Users.Where(user => user.UserId == userId && user.ProvisioningPending)
                .ExecuteUpdateAsync(set => set.SetProperty(user => user.ProvisioningPending, false)
                    .SetProperty(user => user.IsActive, true), ct);
            if (changed > 0)
            {
                _context.RecordAudit(null, "STAFF_PROVISIONED", "User", userId.ToString());
            }

            return changed > 0;
        }

        // Called inside UnitOfWork.ExecuteInTransactionAsync to protect concurrent changes.
        public async Task<(int Status, User? User)> CreateEmployeeAsync(Guid actorId, User user, string[] adminRoles, CancellationToken ct, Guid? restaurantId = null, string[]? staffRoles = null)
        {
            var actor = await _context.Users.AsNoTracking().SingleOrDefaultAsync(value => value.UserId == actorId, ct);
            var platform = actor is not null && actor.IsActive && adminRoles.Contains(actor.RoleId);
            if (!platform && (actor is null || !actor.IsActive || actor.RoleId != "admin"
                || !restaurantId.HasValue || actor.RestaurantId != restaurantId))
            {
                return (403, null);
            }

            if (!platform && (user.RestaurantId != restaurantId || !(staffRoles ?? []).Contains(user.RoleId)))
            {
                return (403, null);
            }

            var assignedRole = await _context.Roles.Where(r => r.RoleId == user.RoleId).Select(r => r.RoleId).FirstOrDefaultAsync(ct);
            if (assignedRole is null)
            {
                return (400, null);
            }

            user.RoleId = assignedRole;
            var email = user.Email.ToLowerInvariant();
            var name = user.UserName.ToLowerInvariant();
            if (await LoginExistsAsync(user.UserId, name, email, ct))
            {
                return (409, null);
            }

            _context.Users.Add(user);
            _context.RecordAudit(actorId, "CREATE_USER", "User", user.UserId.ToString(), null,
                new
                {
                    user.UserName,
                    user.Email,
                    user.FullName,
                    user.PhoneNumber,
                    user.RoleId,
                    user.IsActive
                });
            return (201, user);
        }

        public async Task<(int Status, User? User)> ChangeAccessAsync(Guid actorId, Guid id, string? roleId, bool? isActive, string[] adminRoles, CancellationToken ct, Guid? restaurantId = null, string[]? staffRoles = null)
        {
            var actor = await _context.Users.AsNoTracking().SingleOrDefaultAsync(value => value.UserId == actorId, ct);
            var platform = actor is not null && actor.IsActive && adminRoles.Contains(actor.RoleId);
            if (!platform && (actor is null || !actor.IsActive || actor.RoleId != "admin"
                || !restaurantId.HasValue || actor.RestaurantId != restaurantId))
            {
                return (403, null);
            }

            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == id, ct);
            if (user is null)
            {
                return (404, null);
            }

            if (!platform && (user.RestaurantId != restaurantId || !(staffRoles ?? []).Contains(user.RoleId)
                || (roleId is not null && !(staffRoles ?? []).Contains(roleId))))
            {
                return (403, null);
            }

            if (user.ProvisioningPending || await HasPendingTransferAsync(id, ct))
            {
                return (409, null);
            }

            var nextRole = roleId is null ? user.RoleId : await _context.Roles.Where(r => r.RoleId == roleId).Select(r => r.RoleId).FirstOrDefaultAsync(ct);
            if (nextRole is null)
            {
                return (400, null);
            }

            var nextActive = isActive ?? user.IsActive;
            if (user.IsActive && adminRoles.Contains(user.RoleId) && (!nextActive || !adminRoles.Contains(nextRole))
                && !await _context.Users.AnyAsync(u => u.UserId != id && u.IsActive && adminRoles.Contains(u.RoleId), ct))
            {
                return (409, null);
            }

            var now = DateTime.UtcNow;
            await _context.Users.Where(u => u.UserId == id).ExecuteUpdateAsync(set => set
                .SetProperty(u => u.RoleId, nextRole).SetProperty(u => u.IsActive, nextActive)
                .SetProperty(u => u.UpdatedAt, (DateTime?)now), ct);
            if (!nextActive || nextRole != user.RoleId)
            {
                var revokedSessions = await _context.UserSessions.AsNoTracking()
                    .Where(session => session.UserId == id && session.RevokedAt == null).ToListAsync(ct);
                await _context.UserSessions.Where(s => s.UserId == id && s.RevokedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, (DateTime?)now), ct);
                foreach (var session in revokedSessions)
                {
                    _context.RecordAudit(actorId, "REVOKE_SESSION", "UserSession", session.UserSessionId.ToString(),
                        new { session.RevokedAt },
                        new { RevokedAt = now, Reason = "ACCESS_CHANGED" });
                }
            }

            _context.RecordAudit(actorId, roleId is null ? "SET_STATUS" : "SET_ROLE", "User", id.ToString(),
                new { user.RoleId, user.IsActive },
                new { RoleId = nextRole, IsActive = nextActive });
            user.RoleId = nextRole;
            user.IsActive = nextActive;
            user.UpdatedAt = now;
            return (200, user);
        }
    }
}
