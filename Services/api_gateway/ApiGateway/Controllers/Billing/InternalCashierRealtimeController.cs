using ApiGateway.Controllers.Notifications;
using ApiGateway.Realtime;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;
using Shared.Common.Realtime;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/internal/cashier/realtime")]
public sealed class InternalCashierRealtimeController(
    IRestaurantStaffRealtimePublisher publisher,
    IConfiguration configuration,
    ITableSessionRealtimePublisher? tableSessionRealtimePublisher = null) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Publish([FromBody] IReadOnlyList<CashierStateEvent> events, CancellationToken ct)
    {
        if (!InternalNotificationController.HasValidServiceKey(configuration, Request))
        {
            return StatusCode(403, new ResponseDTO("Không có quyền phát sự kiện nội bộ.", 403));
        }

        if (events is null || events.Count is < 1 or > 100 || events.Any(value => value is null
            || value.EventId == Guid.Empty || value.RestaurantId == Guid.Empty
            || value.Scope is not ("orders" or "joint-bills" or "billing" or "tables") || string.IsNullOrWhiteSpace(value.Action)
            || value.TableSessionIds is null || value.TableSessionIds.Count is < 1 or > 20
            || value.TableSessionIds.Any(id => id == Guid.Empty)
            || (value.Scope == "billing" && (!value.BillId.HasValue || value.BillId == Guid.Empty))
            || (value.Scope == "orders" && (!value.TableSessionId.HasValue || value.OrderId is null))
            || (value.Scope == "joint-bills" && (!value.JointBillId.HasValue || value.JointBillId == Guid.Empty))))
        {
            return BadRequest(new ResponseDTO("Sự kiện thu ngân không hợp lệ.", 400));
        }

        foreach (var value in events)
        {
            await publisher.PublishCashierCommittedAsync(new RestaurantStaffRealtimeEvent
            {
                EventId = value.EventId,
                RestaurantId = value.RestaurantId,
                Scope = value.Scope,
                Action = value.Action,
                JointBillId = value.JointBillId,
                BillId = value.BillId,
                OrderId = value.OrderId,
                TableSessionId = value.TableSessionId,
                TableSessionIds = value.TableSessionIds,
                TableIds = value.TableIds,
                Status = value.Status,
                OccurredAt = value.OccurredAt
            }, ct);

            if (tableSessionRealtimePublisher is null)
            {
                continue;
            }

            foreach (var sessionId in value.TableSessionIds.Distinct())
            {
                if (value.Scope == "orders")
                {
                    await tableSessionRealtimePublisher.PublishOrdersUpdatedAsync(new TableSessionOrdersRealtimeEvent
                    {
                        TableSessionId = sessionId,
                        OrderId = value.OrderId,
                        Action = value.Action
                    }, ct);
                }
                else
                {
                    await tableSessionRealtimePublisher.PublishBillingUpdatedAsync(new TableSessionBillingRealtimeEvent
                    {
                        TableSessionId = sessionId,
                        BillId = value.BillId,
                        Action = value.Action
                    }, ct);
                }
            }
        }

        return Ok(new ResponseDTO("Thành công.", 200, true, null));
    }
}
