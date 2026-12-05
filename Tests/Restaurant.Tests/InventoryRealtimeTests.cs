using ApiGateway.Controllers.Inventory;
using ApiGateway.Controllers.Ordering;
using ApiGateway.DTOs.Inventory;
using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Inventory;
using Backend.Contracts.Ordering;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Restaurant.Tests;

public sealed class InventoryRealtimeTests
{
    [Fact]
    public async Task RestaurantStaffRealtimePublisherSendsInventoryUpdatedToRestaurantGroup()
    {
        var restaurantId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var hubContext = new RecordingHubContext();
        var publisher = new RestaurantStaffRealtimePublisher(
            hubContext,
            NullLogger<RestaurantStaffRealtimePublisher>.Instance);

        await publisher.PublishInventoryUpdatedAsync(new RestaurantStaffRealtimeEvent
        {
            RestaurantId = restaurantId,
            Scope = "inventory",
            Action = "receipt_confirmed",
            GoodsReceiptId = receiptId
        }, CancellationToken.None);

        Assert.Single(hubContext.Sent);
        var (groupName, method, arg) = hubContext.Sent[0];
        Assert.Equal(RestaurantStaffHub.RestaurantGroup(restaurantId), groupName);
        Assert.Equal("InventoryUpdated", method);
        var payload = Assert.IsType<RestaurantStaffRealtimeEvent>(arg);
        Assert.Equal("inventory", payload.Scope);
        Assert.Equal("receipt_confirmed", payload.Action);
        Assert.Equal(receiptId, payload.GoodsReceiptId);
    }

    [Fact]
    public async Task InventoryAndKitchenControllersPublishInventoryUpdatedEvents()
    {
        var restaurantId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var issueId = Guid.NewGuid();
        var ingredientId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var publisher = new RecordingStaffPublisher();
        var scopeResolver = new StaticScopeResolver(restaurantId);

        var receiptController = new GoodsReceiptController(
            new FakeGoodsReceiptGrpcClient(receiptId, ingredientId, unitId),
            publisher,
            scopeResolver)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await receiptController.Create(new ReceiptWriteDTO
        {
            GoodsReceiptId = receiptId,
            Note = "Nhap kho",
            Items =
            [
                new ReceiptLineDTO
                {
                    IngredientId = ingredientId,
                    UnitId = unitId,
                    ReceivedQuantity = 10,
                    PurchaseUnitPrice = 20000,
                    ExpiryDate = new DateOnly(2027, 1, 1)
                }
            ]
        }, CancellationToken.None);
        await receiptController.Confirm(receiptId, CancellationToken.None);

        var issueController = new StockIssueController(
            new FakeStockIssueGrpcClient(issueId),
            publisher,
            scopeResolver)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await issueController.Create(new StockIssueWriteDTO
        {
            StockIssueId = issueId,
            Reason = "Xuat kho",
            Items = [new StockIssueLineDTO { IngredientId = ingredientId, Quantity = 2 }]
        }, CancellationToken.None);

        var ingredientController = new IngredientController(
            new FakeIngredientGrpcClient(ingredientId),
            publisher,
            scopeResolver)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await ingredientController.Update(
            ingredientId,
            new IngredientWriteDTO { IngredientName = "Thit bo", BaseUnit = "kg", LowStockThreshold = 5 },
            CancellationToken.None);

        var kitchenController = new KitchenTaskController(
            new FakeKitchenGrpcClient(orderId, taskId),
            new FakeTableGrpcClient(),
            new NoopSessionPublisher(),
            new NoopKitchenPublisher(),
            scopeResolver,
            Options.Create(new OrderingClientSettings { TimeoutSeconds = 10 }),
            staffRealtimePublisher: publisher)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await kitchenController.SetStatus(taskId, new KitchenTaskStatusDTO { Status = "Cooking", Version = "v1" }, CancellationToken.None);
        await kitchenController.StartBatch(new KitchenBatchActionDTO { TaskIds = [taskId] }, CancellationToken.None);

        Assert.Equal(
            [
                "receipt_created",
                "receipt_confirmed",
                "stock_issued",
                "ingredient_updated",
                "kitchen_deducted",
                "kitchen_batch_deducted"
            ],
            publisher.InventoryEvents.Select(e => e.Action).ToArray());
        Assert.All(publisher.InventoryEvents, e =>
        {
            Assert.Equal(restaurantId, e.RestaurantId);
            Assert.Equal("inventory", e.Scope);
        });
        Assert.Equal(receiptId, publisher.InventoryEvents[0].GoodsReceiptId);
        Assert.Equal(issueId, publisher.InventoryEvents[2].StockIssueId);
        Assert.Equal(ingredientId, publisher.InventoryEvents[3].IngredientId);
        Assert.Equal(orderId, publisher.InventoryEvents[4].OrderId);
    }

    private sealed class RecordingStaffPublisher : IRestaurantStaffRealtimePublisher
    {
        public List<RestaurantStaffRealtimeEvent> WaiterEvents { get; } = [];
        public List<RestaurantStaffRealtimeEvent> InventoryEvents { get; } = [];

        public Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            WaiterEvents.Add(payload);
            return Task.CompletedTask;
        }

        public Task PublishInventoryUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            InventoryEvents.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticScopeResolver(Guid restaurantId) : IRestaurantStaffScopeResolver
    {
        public Task<Guid?> ResolveRestaurantIdAsync(HttpContext? httpContext, CancellationToken ct)
            => Task.FromResult<Guid?>(restaurantId);
    }

    private sealed class NoopSessionPublisher : ITableSessionRealtimePublisher
    {
        public Task PublishOrdersUpdatedAsync(TableSessionOrdersRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
        public Task PublishStaffCallUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
        public Task PublishPaymentRequestUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
        public Task PublishBillingUpdatedAsync(TableSessionBillingRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NoopKitchenPublisher : IKitchenRealtimePublisher
    {
        public Task PublishKitchenUpdatedAsync(KitchenRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeTableGrpcClient : TableGrpc.TableGrpcClient
    {
        public override AsyncUnaryCall<TableCodeListReply> GetDisplayCodesAsync(TableCodeListRequest request, CallOptions options)
            => Unary(new TableCodeListReply());
    }

    private sealed class FakeGoodsReceiptGrpcClient(Guid receiptId, Guid ingredientId, Guid unitId)
        : GoodsReceiptGrpc.GoodsReceiptGrpcClient
    {
        public override AsyncUnaryCall<ReceiptInfo> CreateAsync(ReceiptWriteRequest request, CallOptions options)
            => Unary(Receipt("Draft"));

        public override AsyncUnaryCall<ReceiptInfo> ConfirmAsync(InventoryIdRequest request, CallOptions options)
            => Unary(Receipt("Confirmed"));

        private ReceiptInfo Receipt(string status)
        {
            var info = new ReceiptInfo
            {
                Id = receiptId.ToString(),
                Code = "PN-001",
                Status = status,
                CreatedBy = Guid.NewGuid().ToString(),
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                Note = "Nhap kho"
            };
            info.Items.Add(new ReceiptLine
            {
                IngredientId = ingredientId.ToString(),
                UnitId = unitId.ToString(),
                ReceivedQuantity = "10",
                PurchaseUnitPrice = "20000",
                ExpiryDate = "2027-01-01"
            });
            return info;
        }
    }

    private sealed class FakeStockIssueGrpcClient(Guid issueId) : StockIssueGrpc.StockIssueGrpcClient
    {
        public override AsyncUnaryCall<StockIssueInfo> CreateAsync(StockIssueWriteRequest request, CallOptions options)
        {
            return Unary(new StockIssueInfo
            {
                Id = issueId.ToString(),
                CreatedBy = Guid.NewGuid().ToString(),
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                Reason = request.Reason
            });
        }
    }

    private sealed class FakeIngredientGrpcClient(Guid ingredientId) : IngredientGrpc.IngredientGrpcClient
    {
        public override AsyncUnaryCall<IngredientInfo> UpdateAsync(IngredientWriteRequest request, CallOptions options)
        {
            return Unary(new IngredientInfo
            {
                Id = ingredientId.ToString(),
                Code = "ING-01",
                Name = request.Name,
                BaseUnit = request.BaseUnit,
                StockQuantity = "10",
                LowStockThreshold = request.LowStockThreshold,
                IsActive = true,
                IsLowStock = false,
                StockVersion = "v1"
            });
        }
    }

    private sealed class FakeKitchenGrpcClient(Guid orderId, Guid taskId) : KitchenTaskGrpc.KitchenTaskGrpcClient
    {
        public override AsyncUnaryCall<KitchenTaskInfo> SetStatusAsync(KitchenTaskStatusRequest request, CallOptions options)
        {
            return Unary(new KitchenTaskInfo
            {
                KitchenTaskId = taskId.ToString(),
                KitchenStationId = Guid.NewGuid().ToString(),
                KitchenStationCode = "HOT",
                KitchenStationName = "Hot",
                OrderItemId = Guid.NewGuid().ToString(),
                OrderId = orderId.ToString(),
                OrderNumber = "OD-001",
                ItemId = Guid.NewGuid().ToString(),
                NameSnapshot = "Pho",
                Quantity = 1,
                Status = request.Status,
                Priority = 50,
                QueuedAt = DateTimeOffset.UtcNow.ToString("O"),
                Version = "v2",
                Channel = "DineIn"
            });
        }

        public override AsyncUnaryCall<KitchenBatchActionReply> StartBatchAsync(KitchenBatchActionRequest request, CallOptions options)
            => Unary(new KitchenBatchActionReply { AffectedCount = 1, Status = "Cooking" });
    }

    private sealed class RecordingHubContext : IHubContext<RestaurantStaffHub>
    {
        private readonly RecordingClients clients = new();
        public List<(string GroupName, string Method, object? Arg)> Sent => clients.Sent;
        public IHubClients Clients => clients;
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class RecordingClients : IHubClients
    {
        public List<(string GroupName, string Method, object? Arg)> Sent { get; } = [];
        public IClientProxy All => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Client(string connectionId) => throw new NotSupportedException();
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        public IClientProxy Group(string groupName) => new RecordingProxy(Sent, groupName);
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy User(string userId) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }

    private sealed class RecordingProxy(List<(string GroupName, string Method, object? Arg)> sent, string groupName) : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            sent.Add((groupName, method, args.FirstOrDefault()));
            return Task.CompletedTask;
        }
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
