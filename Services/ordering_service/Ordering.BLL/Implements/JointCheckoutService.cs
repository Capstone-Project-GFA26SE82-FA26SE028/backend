using Ordering.BLL.Interfaces;
using Ordering.Common.Exceptions;
using Ordering.DAL.Interfaces;
using Ordering.DAL.Models;
using Shared.Common.Billing;

namespace Ordering.BLL.Implements;

public sealed class JointCheckoutService(ICheckoutLockRepository locks, IOrderRepository orders,
    IOrderingTransaction transaction, ICheckoutAccess access, IBillingSessionClient sessions,
    ICheckoutReleaseAuthorization releaseAuthorization, TimeProvider clock) : IJointCheckoutService
{
    public async Task Execute(JointCheckoutCommand command, string operation, CancellationToken ct)
    {
        if (command.JointBillId == Guid.Empty || command.RestaurantId == Guid.Empty
            || command.Members is null || command.Members.Count is < 1 or > 20 || operation is not ("Freeze" or "Release" or "Bind")
            || command.Members.Any(value => value is null || value.SourceHash is null || value.TableSessionId == Guid.Empty || value.CheckoutId == Guid.Empty
                || value.SourceHash.Length != 64 || !value.SourceHash.All(Uri.IsHexDigit))
            || command.Members.Select(value => value.TableSessionId).Distinct().Count() != command.Members.Count
            || command.Members.Select(value => value.CheckoutId).Distinct().Count() != command.Members.Count
            || (operation == "Bind" && (!command.BillId.HasValue || command.BillId == Guid.Empty)))
        {
            throw new OrderingException(400, "Nhóm phiên thanh toán không hợp lệ.");
        }

        foreach (var member in command.Members.OrderBy(value => value.TableSessionId))
        {
            await access.RequireAsync(member.TableSessionId, string.Empty, true, ct);
            if (await sessions.GetRestaurantIdAsync(member.TableSessionId, ct) != command.RestaurantId)
            {
                throw new OrderingException(403, "Các phiên phải thuộc cùng nhà hàng.");
            }

            if (operation == "Release")
            {
                await releaseAuthorization.RequireAsync(member.TableSessionId, member.CheckoutId, ct);
            }
        }

        await transaction.ExecuteAsync(async () =>
        {
            foreach (var member in command.Members.OrderBy(value => value.TableSessionId))
            {
                await locks.LockSessionAsync(member.TableSessionId, ct);
            }

            foreach (var member in command.Members)
            {
                var value = await locks.GetByIdAsync(member.CheckoutId, ct);
                var active = await locks.GetActiveAsync(member.TableSessionId, ct);
                if ((value is not null && value.TableSessionRef != member.TableSessionId)
                    || (active is not null && active.CheckoutId != member.CheckoutId
                        && !(operation == "Release" && value?.ReleasedAt is not null)))
                {
                    throw new OrderingException(409, "Phiên đã thuộc yêu cầu thanh toán khác.");
                }

                if (operation == "Freeze")
                {
                    if (value?.ReleasedAt is not null)
                    {
                        throw new OrderingException(409, "Yêu cầu đã hủy, không được sử dụng lại.");
                    }

                    var source = await orders.GetForBillingAsync(member.TableSessionId, ct);
                    if (source.Any(order => order.Status == "PendingConfirmation")
                        || CheckoutLockService.Hash(source) != member.SourceHash)
                    {
                        throw new OrderingException(409, "Tạm tính đã thay đổi. Vui lòng xem lại trước khi lập hóa đơn.");
                    }

                    if (value is null)
                    {
                        value = new CheckoutLock
                        {
                            CheckoutId = member.CheckoutId,
                            TableSessionRef = member.TableSessionId,
                            CreatedAt = clock.GetUtcNow().UtcDateTime,
                            SourceHash = member.SourceHash,
                            Status = "Frozen"
                        };
                        locks.Add(value);
                    }

                    if (value.Status != "Frozen" || value.SourceHash != member.SourceHash)
                    {
                        throw new OrderingException(409, "Bản chụp gọi món không khớp.");
                    }
                }
                else if (operation == "Bind")
                {
                    if (value is null || value.Status != "Frozen" || value.ReleasedAt.HasValue
                        || value.SourceHash != member.SourceHash
                        || (value.BillIdRef.HasValue && value.BillIdRef != command.BillId))
                    {
                        throw new OrderingException(409, "Nhóm phiên chưa được khóa với hóa đơn này.");
                    }

                    value.BillIdRef = command.BillId;
                }
                else
                {
                    if (value is null)
                    {
                        value = new CheckoutLock
                        {
                            CheckoutId = member.CheckoutId,
                            TableSessionRef = member.TableSessionId,
                            CreatedAt = clock.GetUtcNow().UtcDateTime
                        };
                        locks.Add(value);
                    }

                    value.Status = "Released";
                    value.ReleasedAt ??= clock.GetUtcNow().UtcDateTime;
                }
            }

            return true;
        }, ct);
    }
}
