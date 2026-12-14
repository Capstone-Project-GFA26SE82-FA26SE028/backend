using ApiGateway.DTOs.Inventory;
using ApiGateway.Realtime;
using ApiGateway.Swagger;
using Backend.Contracts.Inventory;
using Microsoft.AspNetCore.Mvc;

namespace ApiGateway.Controllers.Inventory;

[ApiController]
[Route("api/units")]
[RequireBearerToken]
public sealed class UnitController(
    UnitGrpc.UnitGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    IRestaurantStaffScopeResolver? scopeResolver = null) : InventoryControllerBase
{
    [HttpPost]
    public Task<IActionResult> Create(UnitWriteDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.CreateAsync(new UnitWriteRequest
            {
                Code = body.Code,
                Name = body.Name
            }, Options(ct));
            await PublishInventoryUpdateAsync(staffRealtimePublisher, scopeResolver, "unit_created", ct);
            return Map(reply);
        }, ct, 201);
    }

    [HttpGet]
    public Task<IActionResult> GetAll(CancellationToken ct)
    {
        return Execute(async () => (await client.GetAllAsync(new UnitListRequest(), Options(ct))).Items.Select(Map).ToList(), ct);
    }

    private static object Map(UnitInfo unit)
    {
        return new
        {
            UnitId = unit.Id,
            unit.Code,
            unit.Name
        };
    }
}
