using System.Text.Json;
using Backend.Contracts.Inventory;
using Grpc.Core;
using Inventory.BLL.Services;
using Inventory.Common;
using Shared.Common.Billing;

namespace Inventory.API.GrpcServices;

public sealed class BillStockReturnGrpcService(BillStockReturnService service) : BillStockReturnGrpc.BillStockReturnGrpcBase
{
    public override async Task<BillStockReturnPayload> Commit(BillStockReturnPayload request, ServerCallContext context)
    {
        return Reply(await service.Commit(Read(request), context.CancellationToken));
    }

    public override async Task<BillStockReturnPayload> Reverse(BillStockReturnPayload request, ServerCallContext context)
    {
        return Reply(await service.Reverse(Read(request), context.CancellationToken));
    }

    private static BillStockReturnCommand Read(BillStockReturnPayload request)
    {
        try
        {
            return JsonSerializer.Deserialize<BillStockReturnCommand>(request.Payload)
                ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new InventoryException(400, "Dữ liệu trả món không hợp lệ.");
        }
    }

    private static BillStockReturnPayload Reply(BillStockReturnResult result)
    {
        return new BillStockReturnPayload
        {
            Payload = JsonSerializer.Serialize(result)
        };
    }
}
