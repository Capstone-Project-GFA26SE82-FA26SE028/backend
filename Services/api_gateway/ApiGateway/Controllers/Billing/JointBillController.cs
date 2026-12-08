using System.Text.Json;
using ApiGateway.DTOs.Billing;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Billing;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[Route("api/restaurants/{restaurantId:guid}/joint-bills")]
[RequireBearerToken]
public sealed class JointBillController(JointBillGrpc.JointBillGrpcClient client,
    IOptions<BillingClientSettings> settings) : BillingControllerBase(settings)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [HttpPost("preview")]
    public Task<IActionResult> Preview(Guid restaurantId, [FromBody] JointBillRequestDTO request, CancellationToken ct)
    {
        return Call(restaurantId, Guid.Empty, request, client.PreviewAsync, ct);
    }

    [HttpPost]
    public Task<IActionResult> Create(Guid restaurantId, [FromHeader(Name = "Idempotency-Key")] Guid key,
        [FromBody] JointBillRequestDTO request, CancellationToken ct)
    {
        return Call(restaurantId, key, request, client.CreateAsync, ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Call(restaurantId, id, null, client.GetByIdAsync, ct);
    }

    [HttpPost("{id:guid}/print")]
    public Task<IActionResult> Print(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Call(restaurantId, id, null, client.PrintAsync, ct);
    }

    [HttpPost("{id:guid}/recall")]
    public Task<IActionResult> Recall(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Call(restaurantId, id, null, client.RecallAsync, ct);
    }

    [HttpPost("{id:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Call(restaurantId, id, null, client.CancelAsync, ct);
    }

    private Task<IActionResult> Call(Guid restaurantId, Guid id, JointBillRequestDTO? request,
        Func<JointBillCommand, CallOptions, AsyncUnaryCall<JointBillPayload>> call, CancellationToken ct)
    {
        return ExecuteWithStatus(async options =>
        {
            var reply = await call(new JointBillCommand
            {
                RestaurantId = restaurantId.ToString(),
                JointBillId = id.ToString(),
                Payload = JsonSerializer.Serialize(request, Json)
            }, options);
            var value = JsonSerializer.Deserialize<JsonElement>(reply.Payload);
            return ((object)value, value.GetProperty("httpStatus").GetInt32());
        }, ct);
    }
}
