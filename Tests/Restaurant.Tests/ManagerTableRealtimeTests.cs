using ApiGateway.Controllers.RestaurantManagement;
using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using Backend.Contracts.Restaurant;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Restaurant.Tests;

public sealed class ManagerTableRealtimeTests
{
    [Fact]
    public async Task AreaTableAndQrControllersPublishWaiterUpdatedTableEvents()
    {
        var restaurantId = Guid.NewGuid();
        var areaId = Guid.NewGuid();
        var tableId = Guid.NewGuid();
        var qrId = Guid.NewGuid();

        var publisher = new RecordingStaffPublisher();
        var areaClient = new FakeAreaGrpcClient(restaurantId, areaId);
        var tableClient = new FakeTableGrpcClient(areaId, tableId);
        var qrClient = new FakeQrGrpcClient(areaId, tableId, qrId);

        var areaController = new AreaController(areaClient, publisher)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await areaController.Create(new AreaWriteDto { RestaurantId = restaurantId, AreaCode = "A1", AreaName = "Main" }, CancellationToken.None);
        await areaController.Update(areaId, new AreaWriteDto { RestaurantId = restaurantId, AreaCode = "A1", AreaName = "Main 2" }, CancellationToken.None);
        await areaController.SetStatus(areaId, new StatusDto { IsActive = false, Version = "v1" }, CancellationToken.None);
        await areaController.Delete(areaId, CancellationToken.None);

        var tableController = new TableController(tableClient, publisher, areaClient)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await tableController.Create(new TableWriteDto { AreaId = areaId, TableCode = "T01", Capacity = 4 }, CancellationToken.None);
        await tableController.Update(tableId, new TableWriteDto { AreaId = areaId, TableCode = "T01", Capacity = 6, Version = "v1" }, CancellationToken.None);
        await tableController.SetStatus(tableId, new StatusDto { IsActive = true, Version = "v1" }, CancellationToken.None);
        await tableController.AssignArea(tableId, new AssignAreaDto { AreaId = areaId, Version = "v2" }, CancellationToken.None);
        await tableController.Delete(tableId, "v3", CancellationToken.None);

        var qrController = new QrController(qrClient, publisher, areaClient)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await qrController.Create(tableId, CancellationToken.None);
        await qrController.Regenerate(tableId, new RegenerateQrDto { ExpectedQrId = qrId }, CancellationToken.None);

        Assert.Equal(
            [
                "area_created", "area_updated", "area_status_changed", "area_deleted",
                "table_created", "table_updated", "table_status_changed", "table_area_assigned", "table_deleted",
                "qr_created", "qr_regenerated"
            ],
            publisher.Events.Select(e => e.Action).ToArray());
        Assert.All(publisher.Events, e =>
        {
            Assert.Equal(restaurantId, e.RestaurantId);
            Assert.Equal("tables", e.Scope);
        });
        Assert.Equal(tableId, publisher.Events[4].TableId);
        Assert.Equal(tableId, publisher.Events[9].TableId);
        Assert.Equal(tableId, publisher.Events[10].TableId);
    }

    private sealed class RecordingStaffPublisher : IRestaurantStaffRealtimePublisher
    {
        public List<RestaurantStaffRealtimeEvent> Events { get; } = [];

        public Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            Events.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAreaGrpcClient(Guid restaurantId, Guid areaId) : AreaGrpc.AreaGrpcClient
    {
        public override AsyncUnaryCall<AreaInfo> GetByIdAsync(IdRequest request, CallOptions options)
            => Unary(Area());

        public override AsyncUnaryCall<AreaInfo> CreateAsync(AreaInfo request, CallOptions options)
            => Unary(Area());

        public override AsyncUnaryCall<AreaInfo> UpdateAsync(AreaInfo request, CallOptions options)
            => Unary(Area());

        public override AsyncUnaryCall<AreaInfo> SetStatusAsync(StatusRequest request, CallOptions options)
            => Unary(Area());

        public override AsyncUnaryCall<Empty> DeleteAsync(IdRequest request, CallOptions options)
            => Unary(new Empty());

        private AreaInfo Area() => new()
        {
            AreaId = areaId.ToString(),
            RestaurantId = restaurantId.ToString(),
            AreaCode = "A1",
            AreaName = "Main",
            ServiceType = "DineIn",
            SpaceType = "Indoor",
            IsActive = true
        };
    }

    private sealed class FakeTableGrpcClient(Guid areaId, Guid tableId) : TableGrpc.TableGrpcClient
    {
        public override AsyncUnaryCall<TableInfo> GetByIdAsync(IdRequest request, CallOptions options)
            => Unary(Table());

        public override AsyncUnaryCall<TableInfo> CreateAsync(TableInfo request, CallOptions options)
            => Unary(Table());

        public override AsyncUnaryCall<TableInfo> UpdateAsync(TableInfo request, CallOptions options)
            => Unary(Table());

        public override AsyncUnaryCall<TableInfo> SetStatusAsync(StatusRequest request, CallOptions options)
            => Unary(Table());

        public override AsyncUnaryCall<TableInfo> AssignAreaAsync(AssignAreaRequest request, CallOptions options)
            => Unary(Table());

        public override AsyncUnaryCall<Empty> DeleteAsync(IdRequest request, CallOptions options)
            => Unary(new Empty());

        private TableInfo Table() => new()
        {
            TableId = tableId.ToString(),
            AreaId = areaId.ToString(),
            TableCode = "T01",
            Capacity = 4,
            IsActive = true,
            CleaningStatus = "Clean",
            Version = "v1"
        };
    }

    private sealed class FakeQrGrpcClient(Guid areaId, Guid tableId, Guid qrId) : QrGrpc.QrGrpcClient
    {
        public override AsyncUnaryCall<QrCreatedReply> CreateAsync(IdRequest request, CallOptions options)
            => Unary(Created());

        public override AsyncUnaryCall<QrCreatedReply> RegenerateAsync(QrRegenerateRequest request, CallOptions options)
            => Unary(Created());

        private QrCreatedReply Created() => new()
        {
            Qr = new QrInfo
            {
                QrId = qrId.ToString(),
                TableId = tableId.ToString(),
                TableCode = "T01",
                AreaId = areaId.ToString(),
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                IsUsable = true
            },
            MenuUrl = "https://example.test/menu",
            Token = "qr-token",
            Png = ByteString.CopyFrom([1, 2, 3])
        };
    }

    private static AsyncUnaryCall<T> Unary<T>(T value) where T : class
    {
        return new AsyncUnaryCall<T>(
            Task.FromResult(value),
            Task.FromResult(new Metadata()),
            () => Status.DefaultSuccess,
            () => new Metadata(),
            () => { });
    }
}
