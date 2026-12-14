using System.Globalization;
using ApiGateway.DTOs.Billing;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Billing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[Route("api/payments")]
[RequireBearerToken]
public sealed class PaymentController(
    PaymentGrpc.PaymentGrpcClient client,
    IOptions<BillingClientSettings> settings,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null)
    : BillingControllerBase(settings)
{
    [HttpPost("/api/bills/{billId:guid}/payments/cash")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentDTO>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ResponseDTO<PaymentDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> PayCash(Guid billId, CreateCashPaymentDTO body,
        [FromHeader(Name = "Idempotency-Key")] string key, CancellationToken ct)
    {
        return ExecuteWithStatus(async options =>
        {
            var request = new PayCashRequest
            {
                BillId = billId.ToString(),
                CheckoutId = body.CheckoutId.ToString(),
                CashShiftId = body.CashShiftId.ToString(),
                IdempotencyKey = key
            };
            if (body.CashReceived.HasValue)
            {
                request.CashReceived = body.CashReceived.Value.ToString(CultureInfo.InvariantCulture);
            }

            var reply = await client.PayCashAsync(request, options.WithDeadline(DateTime.UtcNow.AddSeconds(45)));
            if (reply.Created)
            {
                Response.Headers.Location = $"/api/payments/{reply.Payment.PaymentId}";
                await staffRealtimePublisher.PublishCashierAsync(
                    reply.Payment.RestaurantId,
                    "billing",
                    "cash_paid",
                    ct,
                    billId: billId,
                    paymentId: CashierRealtimeExtensions.ParseGuidOrNull(reply.Payment.PaymentId));
            }

            return (Map(reply.Payment), reply.Created ? 201 : 200);
        }, ct);
    }

    [HttpGet]
    [HttpGet("/api/restaurants/{restaurantId:guid}/payments")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentListPageDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetAll([FromRoute] Guid? restaurantId, [FromQuery] PaymentListQueryDTO query, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var request = new PaymentListRequest
            {
                Page = query.Page,
                PageSize = query.PageSize
            };
            var targetRestaurantId = restaurantId ?? query.RestaurantId;
            if (targetRestaurantId.HasValue)
            {
                request.RestaurantId = targetRestaurantId.Value.ToString();
            }
            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                request.Search = query.Search.Trim();
            }
            if (!string.IsNullOrWhiteSpace(query.Method))
            {
                request.MethodCode = query.Method.Trim();
            }
            if (!string.IsNullOrWhiteSpace(query.Status))
            {
                request.Status = query.Status.Trim();
            }
            if (!string.IsNullOrWhiteSpace(query.From))
            {
                request.From = query.From.Trim();
            }
            if (!string.IsNullOrWhiteSpace(query.To))
            {
                request.To = query.To.Trim();
            }

            var reply = await client.GetAllAsync(request, options);
            return new PaymentListPageDTO
            {
                Items = reply.Items.Select(MapListItem).ToArray(),
                TotalCount = reply.TotalCount,
                Page = reply.Page,
                PageSize = reply.PageSize,
                Summary = reply.Summary is null
                    ? new PaymentListSummaryDTO()
                    : new PaymentListSummaryDTO
                    {
                        TotalPaidAmount = decimal.Parse(reply.Summary.TotalPaidAmount, CultureInfo.InvariantCulture),
                        PaidCount = reply.Summary.PaidCount,
                        CashPaidAmount = decimal.Parse(reply.Summary.CashPaidAmount, CultureInfo.InvariantCulture),
                        BankTransferPaidAmount = decimal.Parse(reply.Summary.BankTransferPaidAmount, CultureInfo.InvariantCulture),
                        PendingAmount = decimal.Parse(reply.Summary.PendingAmount, CultureInfo.InvariantCulture),
                        PendingCount = reply.Summary.PendingCount
                    }
            };
        }, ct);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async options => Map(await client.GetByIdAsync(new PaymentIdRequest
        {
            PaymentId = id.ToString()
        }, options)), ct);
    }

    private static PaymentListItemDTO MapListItem(PaymentListItemInfo value)
    {
        return new PaymentListItemDTO
        {
            Id = Guid.Parse(value.Id),
            BillId = value.HasBillId && Guid.TryParse(value.BillId, out var billId) ? billId : null,
            BillNumber = value.HasBillNumber ? value.BillNumber : null,
            RestaurantId = Guid.Parse(value.RestaurantId),
            Channel = value.Channel,
            TableLabel = value.TableLabel,
            MethodCode = value.MethodCode,
            Status = value.Status,
            RawStatus = value.RawStatus,
            Currency = value.Currency,
            Amount = decimal.Parse(value.Amount, CultureInfo.InvariantCulture),
            CreatedAt = DateTimeOffset.Parse(value.CreatedAt, CultureInfo.InvariantCulture),
            PaidAt = value.HasPaidAt ? DateTimeOffset.Parse(value.PaidAt, CultureInfo.InvariantCulture) : null,
            CashierUserRef = value.HasCashierUserRef && Guid.TryParse(value.CashierUserRef, out var cashierId) ? cashierId : null,
            CashierName = value.HasCashierName ? value.CashierName : null,
            ShiftLabel = value.HasShiftLabel ? value.ShiftLabel : null,
            Reference = value.HasReference ? value.Reference : null,
            CashReceived = value.HasCashReceived ? decimal.Parse(value.CashReceived, CultureInfo.InvariantCulture) : null,
            ChangeAmount = value.HasChangeAmount ? decimal.Parse(value.ChangeAmount, CultureInfo.InvariantCulture) : null,
            Note = value.HasNote ? value.Note : null
        };
    }

    private static PaymentDTO Map(PaymentInfo value)
    {
        return new PaymentDTO
        {
            PaymentId = Guid.Parse(value.PaymentId),
            BillId = Guid.Parse(value.BillId),
            BillNumber = value.BillNumber,
            RestaurantId = Guid.Parse(value.RestaurantId),
            CheckoutId = Guid.Parse(value.CheckoutId),
            CashShiftId = Guid.Parse(value.CashShiftId),
            CashRegisterId = Guid.Parse(value.CashRegisterId),
            MethodCode = value.MethodCode,
            Status = value.Status,
            Currency = value.Currency,
            Amount = decimal.Parse(value.Amount, CultureInfo.InvariantCulture),
            CashReceived = decimal.Parse(value.CashReceived, CultureInfo.InvariantCulture),
            ChangeAmount = decimal.Parse(value.ChangeAmount, CultureInfo.InvariantCulture),
            ConfirmedByRef = Guid.Parse(value.ConfirmedByRef),
            PaidAt = DateTimeOffset.Parse(value.PaidAt, CultureInfo.InvariantCulture),
            CashMovementId = Guid.Parse(value.CashMovementId)
        };
    }
}
