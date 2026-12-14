using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Restaurant.BLL.Interfaces;
using Restaurant.Common.DTOs;
using Restaurant.Common.Exceptions;
using Restaurant.Common.Settings;
using Restaurant.DAL.Interfaces;
using Restaurant.DAL.Models;

namespace Restaurant.BLL.Implements;

public sealed class GuestAccessService(ITableSessionRepository sessions, IGuestAccessRepository guests,
    IManagementTransaction transaction, IOptions<GuestAccessSettings> settings, IGuestLoyaltyCustomerClient? loyalty = null) : IGuestAccessService
{
    public async Task<Guid> ResolveJoinScope(Guid sessionId, string phoneOrCode, CancellationToken ct)
    {
        var input = ValidateInput(sessionId, phoneOrCode);
        var session = await sessions.GetForOrderingAsync(sessionId, ct)
            ?? throw new ManagementException(404, "Không tìm thấy phiên bàn.");
        ValidateJoin(session, input);
        var restaurants = session.SessionTables.Where(link => link.ReleasedAt == null)
            .Select(link => link.Table.Area.RestaurantId).Distinct().ToArray();
        if (restaurants.Length != 1 || restaurants[0] == Guid.Empty)
        {
            throw new ManagementException(409, "Phiên bàn không xác định duy nhất một nhà hàng đang phục vụ.");
        }

        return restaurants[0];
    }

    public async Task<GuestAccessDto> Join(Guid sessionId, string phoneOrCode, CancellationToken ct)
    {
        var input = ValidateInput(sessionId, phoneOrCode);
        GuestLoyaltyCustomerDto? customer = null;
        Guid? restaurantId = null;
        if (input.Length == 10)
        {
            restaurantId = await ResolveJoinScope(sessionId, input, ct);
            if (loyalty is null)
            {
                throw new ManagementException(503, "Chưa thể gắn khách tích điểm. Vui lòng thử lại, không cần đổi sang mã 3 số.", "LoyaltyLinkUnavailable");
            }

            customer = await loyalty.GetOrCreate(sessionId, restaurantId.Value, input, ct);
            if (customer.CustomerId == Guid.Empty)
            {
                throw new ManagementException(503, "Dịch vụ thành viên chưa trả về hồ sơ hợp lệ.", "LoyaltyLinkUnavailable");
            }
        }

        return await transaction.ExecuteAsync(async () =>
        {
            var session = await sessions.LockAsync(sessionId, ct)
                ?? throw new ManagementException(404, "Không tìm thấy phiên bàn.");
            ValidateJoin(session, input);
            if (customer is not null)
            {
                var currentScope = await sessions.GetForOrderingAsync(sessionId, ct)
                    ?? throw new ManagementException(404, "Không tìm thấy phiên bàn.");
                var branches = currentScope.SessionTables.Where(link => link.ReleasedAt == null)
                    .Select(link => link.Table.Area.RestaurantId).Distinct().ToArray();
                if (branches.Length != 1 || branches[0] != restaurantId)
                {
                    throw new ManagementException(409, "Phạm vi nhà hàng của phiên đã thay đổi. Vui lòng thử lại.");
                }

                if (session.LoyaltyCustomerRef.HasValue && session.LoyaltyCustomerRef != Guid.Empty && session.LoyaltyCustomerRef != customer.CustomerId)
                {
                    throw new ManagementException(409, "Phiên bàn đã gắn khách tích điểm khác. Nhập mã 3 số để vào bàn; hệ thống không tự đổi khách tích điểm.", "LoyaltyCustomerAlreadyLinked");
                }

                session.LoyaltyCustomerRef = customer.CustomerId;
            }

            var code = input[^3..];
            var now = DateTime.UtcNow;
            if (string.IsNullOrEmpty(session.JoinCodeHash))
            {
                var salt = RandomNumberGenerator.GetBytes(16);
                session.JoinCodeHash = Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(HashCode(code, salt));
                session.JoinCodeSetAt = now;
            }

            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var expiresAt = now.AddHours(settings.Value.LifetimeHours);
            var guestId = Guid.NewGuid();
            guests.Add(new GuestAccess
            {
                GuestAccessId = guestId,
                TableSessionId = sessionId,
                TokenHash = HashToken(token),
                CreatedAt = now,
                ExpiredAt = expiresAt
            });
            return new GuestAccessDto
            {
                GuestAccessId = guestId,
                TableSessionId = sessionId,
                ExpiresAt = expiresAt,
                Token = token,
                CustomerId = session.LoyaltyCustomerRef,
                CustomerName = customer?.CustomerName,
                AvailablePoints = customer?.AvailablePoints,
                LoyaltyTierName = customer?.LoyaltyTierName,
                LoyaltyLinkStatus = session.LoyaltyCustomerRef.HasValue ? "Linked" : "NotRequested"
            };
        }, ct);
    }

    private static string ValidateInput(Guid sessionId, string? phoneOrCode)
    {
        var input = phoneOrCode?.Trim() ?? string.Empty;
        if (sessionId == Guid.Empty || (input.Length != 3 && (input.Length != 10 || input[0] != '0'))
            || input.Any(value => value < '0' || value > '9') || (input.Length == 10 && input[1] == '0'))
        {
            throw new ManagementException(400, "Nhập mã gồm 3 chữ số hoặc số điện thoại hợp lệ gồm 10 chữ số bắt đầu bằng 0.");
        }

        return input;
    }

    private static void ValidateJoin(TableSession session, string input)
    {
        if (session.ClosedAt.HasValue || session.Status != "Open")
        {
            throw new ManagementException(409, "Phiên bàn đã đóng hoặc không còn nhận khách.");
        }

        if (string.IsNullOrEmpty(session.JoinCodeHash))
        {
            return;
        }

        var parts = session.JoinCodeHash.Split(':');
        if (parts.Length != 2)
        {
            throw new ManagementException(409, "Mã tham gia phiên bàn không còn hợp lệ. Vui lòng liên hệ nhân viên.");
        }

        try
        {
            if (CryptographicOperations.FixedTimeEquals(HashCode(input[^3..], Convert.FromBase64String(parts[0])),
                Convert.FromBase64String(parts[1])))
            {
                return;
            }
        }
        catch (FormatException)
        {
            throw new ManagementException(409, "Mã tham gia phiên bàn không còn hợp lệ. Vui lòng liên hệ nhân viên.");
        }

        throw new ManagementException(403, "Mã tham gia bàn không chính xác.");
    }

    public async Task<GuestAccessDto> GetMe(Guid sessionId, string token, CancellationToken ct)
    {
        if (token.Length != 64 || !token.All(Uri.IsHexDigit))
        {
            throw new ManagementException(401, "Nhập mã để tham gia bàn.");
        }

        var access = await guests.FindByTokenHashAsync(HashToken(token), ct);
        if (access is null || access.TableSessionId != sessionId || access.RevokedAt != null
            || access.ExpiredAt <= DateTime.UtcNow || access.TableSession.ClosedAt != null
            || access.TableSession.Status != "Open")
        {
            throw new ManagementException(401, "Quyền truy cập phiên bàn không còn hợp lệ.");
        }

        return new GuestAccessDto
        {
            GuestAccessId = access.GuestAccessId,
            TableSessionId = sessionId,
            ExpiresAt = DateTime.SpecifyKind(access.ExpiredAt, DateTimeKind.Utc),
            CustomerId = access.TableSession.LoyaltyCustomerRef,
            LoyaltyLinkStatus = access.TableSession.LoyaltyCustomerRef.HasValue ? "Linked" : "NotRequested"
        };
    }

    public async Task<GuestReceiptAccessDto> VerifyReceiptAccess(Guid sessionId, string token, CancellationToken ct)
    {
        if (sessionId == Guid.Empty)
        {
            throw new ManagementException(400, "Mã phiên bàn không hợp lệ.");
        }

        if (token.Length != 64 || !token.All(Uri.IsHexDigit))
        {
            throw new ManagementException(401, "Yêu cầu quyền truy cập của đúng phiên bàn để xem hóa đơn.");
        }

        var access = await guests.FindByTokenHashAsync(HashToken(token), ct);
        if (access is null || access.TableSessionId != sessionId || access.ExpiredAt <= DateTime.UtcNow)
        {
            throw new ManagementException(401, "Quyền xem hóa đơn của phiên bàn không còn hợp lệ.");
        }

        var sessionState = access.TableSession;
        var validOpen = sessionState.Status == "Open" && sessionState.ClosedAt is null && access.RevokedAt is null;
        var validClosed = sessionState.Status == "Closed" && sessionState.ClosedAt.HasValue
            && (access.RevokedAt is null || access.RevokedAt.Value >= sessionState.ClosedAt.Value);
        if (!validOpen && !validClosed)
        {
            throw new ManagementException(401, "Quyền xem hóa đơn của phiên bàn đã bị thu hồi hoặc không còn hiệu lực.");
        }

        var session = await sessions.GetForBillingAsync(sessionId, ct)
            ?? throw new ManagementException(404, "Không tìm thấy phiên bàn.");
        var owners = session.SessionTables
            .Select(link => link.Table.Area.RestaurantId)
            .Distinct()
            .ToArray();
        if (owners.Length != 1)
        {
            throw new ManagementException(409, "Không xác định được nhà hàng sở hữu phiên bàn.");
        }

        return new GuestReceiptAccessDto
        {
            TableSessionId = sessionId,
            RestaurantId = owners[0],
            SessionStatus = session.Status,
            ClosedAt = session.ClosedAt.HasValue ? DateTime.SpecifyKind(session.ClosedAt.Value, DateTimeKind.Utc) : null,
            CustomerId = session.LoyaltyCustomerRef
        };
    }

    private static byte[] HashCode(string code, byte[] salt)
    {
        return Rfc2898DeriveBytes.Pbkdf2(code, salt, 100000, HashAlgorithmName.SHA256, 32);
    }

    private static string HashToken(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}
