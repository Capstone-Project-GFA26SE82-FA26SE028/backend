using System.Text.Json;
using Backend.Contracts.Ordering;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Ordering.BLL.Interfaces;
using Ordering.Common.Exceptions;
using Shared.Common.Billing;

namespace Ordering.API.GrpcServices;

public sealed class JointCheckoutGrpcService(IJointCheckoutService service) : JointCheckoutGrpc.JointCheckoutGrpcBase
{
    public override Task<Empty> Freeze(JointCheckoutPayload request, ServerCallContext context)
    {
        return Execute(request, "Freeze", context.CancellationToken);
    }

    public override Task<Empty> Release(JointCheckoutPayload request, ServerCallContext context)
    {
        return Execute(request, "Release", context.CancellationToken);
    }

    public override Task<Empty> Bind(JointCheckoutPayload request, ServerCallContext context)
    {
        return Execute(request, "Bind", context.CancellationToken);
    }

    private async Task<Empty> Execute(JointCheckoutPayload request, string operation, CancellationToken ct)
    {
        JointCheckoutCommand command;
        try
        {
            command = JsonSerializer.Deserialize<JointCheckoutCommand>(request.Payload)
                ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new OrderingException(400, "Dữ liệu nhóm phiên không hợp lệ.");
        }

        await service.Execute(command, operation, ct);
        return new Empty();
    }
}
