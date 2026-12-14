using System.Text.Json;
using Backend.Contracts.Ordering;
using Billing.API.Settings;
using Billing.BLL.Interfaces;
using Billing.Common.Exceptions;
using Grpc.Core;
using Microsoft.Extensions.Options;
using Shared.Common.Billing;

namespace Billing.API.Clients;

public sealed class JointCheckoutSourceClient(JointCheckoutGrpc.JointCheckoutGrpcClient client,
    IHttpContextAccessor http, IOptions<RestaurantAccessSettings> settings) : IJointCheckoutSourceClient
{
    public Task FreezeAsync(JointCheckoutCommand command, CancellationToken ct)
    {
        return Call(command, "Freeze", ct);
    }

    public Task ReleaseAsync(JointCheckoutCommand command, CancellationToken ct)
    {
        return Call(command, "Release", ct);
    }

    public Task BindAsync(JointCheckoutCommand command, CancellationToken ct)
    {
        return Call(command, "Bind", ct);
    }

    private async Task Call(JointCheckoutCommand command, string operation, CancellationToken ct)
    {
        var headers = new Metadata
        {
            { "authorization", http.HttpContext?.Request.Headers.Authorization.ToString() ?? string.Empty },
            { "x-restaurant-id", command.RestaurantId.ToString() }
        };
        var options = new CallOptions(headers, DateTime.UtcNow.AddSeconds(settings.Value.TimeoutSeconds), ct);
        var payload = new JointCheckoutPayload
        {
            Payload = JsonSerializer.Serialize(command)
        };
        try
        {
            if (operation == "Freeze")
            {
                await client.FreezeAsync(payload, options);
            }
            else if (operation == "Release")
            {
                await client.ReleaseAsync(payload, options);
            }
            else
            {
                await client.BindAsync(payload, options);
            }
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            var isConflict = error.StatusCode is StatusCode.AlreadyExists or StatusCode.FailedPrecondition or StatusCode.Aborted;
            var message = isConflict && operation == "Release" && !string.IsNullOrWhiteSpace(error.Status.Detail)
                ? error.Status.Detail
                : "Chưa hoàn tất thao tác nhóm phiên. Thử lại cùng Idempotency-Key hoặc hủy yêu cầu.";
            var code = !isConflict
                ? "JointBillPending"
                : operation == "Release"
                    ? "ReturnReversalBlocked"
                    : "PreviewChanged";
            throw new BillingException(error.StatusCode switch
            {
                StatusCode.InvalidArgument => 400,
                StatusCode.Unauthenticated => 401,
                StatusCode.PermissionDenied => 403,
                StatusCode.NotFound => 404,
                StatusCode.AlreadyExists or StatusCode.FailedPrecondition or StatusCode.Aborted => 409,
                _ => 503
            }, message, code);
        }
    }
}
