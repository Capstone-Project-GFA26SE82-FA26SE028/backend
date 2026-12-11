using System.Text.Json;
using Backend.Contracts.Inventory;
using Billing.BLL.Interfaces;
using Billing.Common.Exceptions;
using Grpc.Core;
using Shared.Common.Billing;

namespace Billing.API.Clients;

public sealed class BillReturnInventoryClient(BillStockReturnGrpc.BillStockReturnGrpcClient client,
    IHttpContextAccessor http) : IBillReturnInventoryClient
{
    public Task<BillStockReturnResult> CommitAsync(BillStockReturnCommand request, CancellationToken ct)
    {
        return Call(request, false, ct);
    }

    public async Task ReverseAsync(BillStockReturnCommand request, CancellationToken ct)
    {
        await Call(request, true, ct);
    }

    private async Task<BillStockReturnResult> Call(BillStockReturnCommand request, bool reverse, CancellationToken ct)
    {
        var headers = new Metadata
        {
            { "authorization", http.HttpContext?.Request.Headers.Authorization.ToString() ?? string.Empty },
            { "x-restaurant-id", request.RestaurantId.ToString() }
        };
        var options = new CallOptions(headers, DateTime.UtcNow.AddSeconds(15), ct);
        var payload = new BillStockReturnPayload
        {
            Payload = JsonSerializer.Serialize(request)
        };
        try
        {
            var reply = reverse ? await client.ReverseAsync(payload, options) : await client.CommitAsync(payload, options);
            return JsonSerializer.Deserialize<BillStockReturnResult>(reply.Payload) ?? throw new JsonException();
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            throw new BillingException(error.StatusCode switch
            {
                StatusCode.Unauthenticated => 401,
                StatusCode.PermissionDenied => 403,
                StatusCode.InvalidArgument => 400,
                _ => 503
            }, reverse ? "Chưa hoàn tất hoàn tác trả món. Thử lại Hủy lập hóa đơn; các phiên vẫn được giữ."
                : "Chưa hoàn tất ghi nhận trả món. Thử lại cùng Idempotency-Key hoặc hủy lập hóa đơn.",
                reverse ? "ReturnReversalPending" : "ItemReturnPending");
        }
        catch (JsonException)
        {
            throw new BillingException(503, "Không xác minh được phản hồi kho. Thử lại cùng thao tác.",
                reverse ? "ReturnReversalPending" : "ItemReturnPending");
        }
    }
}
