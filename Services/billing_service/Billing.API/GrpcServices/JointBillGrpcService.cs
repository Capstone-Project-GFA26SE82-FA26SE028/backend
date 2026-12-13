using System.Text.Json;
using Backend.Contracts.Billing;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Grpc.Core;

namespace Billing.API.GrpcServices;

public sealed class JointBillGrpcService(IJointBillService service) : JointBillGrpc.JointBillGrpcBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public override async Task<JointBillPayload> Preview(JointBillCommand request, ServerCallContext context)
    {
        return Map(await service.Preview(Id(request.RestaurantId), Body(request), context.CancellationToken));
    }

    public override async Task<JointBillPayload> Create(JointBillCommand request, ServerCallContext context)
    {
        return Map(await service.Create(Id(request.RestaurantId), Id(request.JointBillId), Body(request), context.CancellationToken));
    }

    public override async Task<JointBillPayload> GetById(JointBillCommand request, ServerCallContext context)
    {
        return Map(await service.GetById(Id(request.RestaurantId), Id(request.JointBillId), context.CancellationToken));
    }

    public override async Task<JointBillPayload> Print(JointBillCommand request, ServerCallContext context)
    {
        return Map(await service.Print(Id(request.RestaurantId), Id(request.JointBillId), context.CancellationToken));
    }

    public override async Task<JointBillPayload> Recall(JointBillCommand request, ServerCallContext context)
    {
        return Map(await service.Recall(Id(request.RestaurantId), Id(request.JointBillId), context.CancellationToken));
    }

    public override async Task<JointBillPayload> Cancel(JointBillCommand request, ServerCallContext context)
    {
        return Map(await service.Cancel(Id(request.RestaurantId), Id(request.JointBillId), context.CancellationToken));
    }

    public override async Task<JointBillPayload> CreateItemCollection(JointBillCommand request, ServerCallContext context)
    {
        return Map(await service.CreateItemCollection(Id(request.RestaurantId), Id(request.JointBillId), Body(request), context.CancellationToken));
    }

    public override async Task<JointBillPayload> CancelItemCollection(JointBillCommand request, ServerCallContext context)
    {
        return Map(await service.CancelItemCollection(Id(request.RestaurantId), Id(request.JointBillId), Body(request), context.CancellationToken));
    }

    private static JointBillRequest Body(JointBillCommand request)
    {
        try
        {
            return JsonSerializer.Deserialize<JointBillRequest>(request.Payload, Json) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new BillingException(400, "Dữ liệu hóa đơn chung không hợp lệ.");
        }
    }

    private static Guid Id(string text)
    {
        if (!Guid.TryParse(text, out var id) || id == Guid.Empty)
        {
            throw new BillingException(400, "Mã nhà hàng hoặc yêu cầu không hợp lệ.");
        }

        return id;
    }

    private static JointBillPayload Map(JointBillResult value)
    {
        return new JointBillPayload
        {
            Payload = JsonSerializer.Serialize(value, Json)
        };
    }
}
