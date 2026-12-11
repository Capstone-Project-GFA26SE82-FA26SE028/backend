using Inventory.BLL.Interfaces;
using Inventory.BLL.Services;
using Inventory.Common;
using Inventory.Common.DTOs;
using Inventory.DAL;
using Inventory.DAL.Models;
using Inventory.DAL.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.UnitOfWorks;
using Xunit;

namespace Inventory.Tests;

public sealed class UnusedReturnInventoryTests
{
    [Fact]
    public async Task RestockAndReverse_WhenCookingOccurred_RestocksLifoAndReversesWithoutDoubleCredit()
    {
        using var f = new Fixture();
        var coca = await f.Ingredient("Coca Cola lon", "lon");
        var lot1 = await f.Lot(coca, 5m, new DateOnly(2027, 1, 1), -3, purchaseAmount: 25000m);
        var lot2 = await f.Lot(coca, 10m, new DateOnly(2027, 2, 1), -1, purchaseAmount: 60000m);

        var taskId = Guid.NewGuid();
        var orderItemId = Guid.NewGuid();
        await f.Issues.DeductForCooking(new CookingDeductionDTO
        {
            CookingEventId = Guid.NewGuid(),
            Items =
            [
                new CookingItemDeductionDTO
                {
                    TaskId = taskId,
                    OrderItemId = orderItemId,
                    DishName = "Coca Cola lon",
                    Quantity = 10,
                    Ingredients =
                    [
                        new StockIssueLineDTO
                        {
                            IngredientId = coca.IngredientId,
                            Quantity = 10m
                        }
                    ]
                }
            ]
        }, default);

        // FIFO deducted 5 from lot1 and 5 from lot2; remaining stock = 5
        Assert.Equal(5m, (await f.Db.Ingredients.SingleAsync(x => x.IngredientId == coca.IngredientId)).StockQuantity);

        var returnEventId = Guid.NewGuid();
        var restock = await f.Issues.RestockForReturn(new ReturnRestockDTO
        {
            ReturnEventId = returnEventId,
            Items =
            [
                new ReturnRestockItemDTO
                {
                    TaskId = taskId,
                    OrderItemId = orderItemId,
                    DishName = "Coca Cola lon",
                    OriginalTaskQuantity = 10,
                    ReturnQuantity = 2
                }
            ]
        }, default);

        Assert.True(restock.Restocked);
        Assert.Equal(returnEventId, restock.StockIssueId);
        var returnMove = Assert.Single(restock.Movements);
        Assert.Equal("Return", returnMove.MovementType);
        Assert.Equal(2m, returnMove.QuantityChange);
        Assert.Equal(lot2, returnMove.GoodsReceiptItemId);

        Assert.Equal(7m, (await f.Db.Ingredients.SingleAsync(x => x.IngredientId == coca.IngredientId)).StockQuantity);
        var lotListAfterRestock = await f.Lots.GetAllAsync(coca.IngredientId, default);
        Assert.Equal(7m, lotListAfterRestock.Single(x => x.GoodsReceiptItemId == lot2).RemainingQuantity);

        // Idempotent retry does not double-credit inventory
        var replay = await f.Issues.RestockForReturn(new ReturnRestockDTO
        {
            ReturnEventId = returnEventId,
            Items =
            [
                new ReturnRestockItemDTO
                {
                    TaskId = taskId,
                    OrderItemId = orderItemId,
                    DishName = "Coca Cola lon",
                    OriginalTaskQuantity = 10,
                    ReturnQuantity = 2
                }
            ]
        }, default);
        Assert.True(replay.Restocked);
        Assert.Equal(7m, (await f.Db.Ingredients.SingleAsync(x => x.IngredientId == coca.IngredientId)).StockQuantity);
        Assert.Single(await f.Db.StockMovements.Where(x => x.MovementType == "Return").ToListAsync());

        // Cancel bill reverses the restock cleanly
        var reversal = await f.Issues.ReverseReturn(returnEventId, default);
        Assert.True(reversal.Reversed);
        var reversalMove = Assert.Single(reversal.Movements);
        Assert.Equal("ReturnReversal", reversalMove.MovementType);
        Assert.Equal(-2m, reversalMove.QuantityChange);
        Assert.Equal(5m, (await f.Db.Ingredients.SingleAsync(x => x.IngredientId == coca.IngredientId)).StockQuantity);

        // Idempotent retry on ReverseReturn does not double-deduct
        var reversalReplay = await f.Issues.ReverseReturn(returnEventId, default);
        Assert.True(reversalReplay.Reversed);
        Assert.Equal(5m, (await f.Db.Ingredients.SingleAsync(x => x.IngredientId == coca.IngredientId)).StockQuantity);

        // Re-creating a new bill returning 3 cans now calculates from net remaining (10) without double credit
        var secondReturnId = Guid.NewGuid();
        var secondRestock = await f.Issues.RestockForReturn(new ReturnRestockDTO
        {
            ReturnEventId = secondReturnId,
            Items =
            [
                new ReturnRestockItemDTO
                {
                    TaskId = taskId,
                    OrderItemId = orderItemId,
                    DishName = "Coca Cola lon",
                    OriginalTaskQuantity = 10,
                    ReturnQuantity = 3
                }
            ]
        }, default);
        Assert.True(secondRestock.Restocked);
        Assert.Equal(3m, secondRestock.Movements.Sum(x => x.QuantityChange));
        Assert.Equal(8m, (await f.Db.Ingredients.SingleAsync(x => x.IngredientId == coca.IngredientId)).StockQuantity);
    }

    [Fact]
    public async Task RestockAndReverse_WhenNoCookingMovementsExist_DoesNotTouchStock()
    {
        using var f = new Fixture();
        var coca = await f.Ingredient("Coca Cola lon", "lon");
        await f.Lot(coca, 10m, new DateOnly(2027, 1, 1), -1);

        var returnEventId = Guid.NewGuid();
        var result = await f.Issues.RestockForReturn(new ReturnRestockDTO
        {
            ReturnEventId = returnEventId,
            Items =
            [
                new ReturnRestockItemDTO
                {
                    TaskId = Guid.NewGuid(),
                    OrderItemId = Guid.NewGuid(),
                    DishName = "Coca Cola lon",
                    OriginalTaskQuantity = 10,
                    ReturnQuantity = 2
                }
            ]
        }, default);

        Assert.False(result.Restocked);
        Assert.Equal(10m, (await f.Db.Ingredients.SingleAsync(x => x.IngredientId == coca.IngredientId)).StockQuantity);
        Assert.Empty(await f.Db.StockIssues.ToListAsync());

        var reversal = await f.Issues.ReverseReturn(returnEventId, default);
        Assert.False(reversal.Reversed);
        Assert.Equal(10m, (await f.Db.Ingredients.SingleAsync(x => x.IngredientId == coca.IngredientId)).StockQuantity);
    }

    [Fact]
    public async Task ReverseReturn_WhenRemainingStockTooLow_ThrowsConflict()
    {
        using var f = new Fixture();
        var coca = await f.Ingredient("Coca Cola lon", "lon");
        await f.Lot(coca, 10m, new DateOnly(2027, 1, 1), -1);

        var taskId = Guid.NewGuid();
        var orderItemId = Guid.NewGuid();
        await f.Issues.DeductForCooking(new CookingDeductionDTO
        {
            CookingEventId = Guid.NewGuid(),
            Items =
            [
                new CookingItemDeductionDTO
                {
                    TaskId = taskId,
                    OrderItemId = orderItemId,
                    DishName = "Coca",
                    Quantity = 10,
                    Ingredients = [new StockIssueLineDTO { IngredientId = coca.IngredientId, Quantity = 10m }]
                }
            ]
        }, default);

        var returnEventId = Guid.NewGuid();
        await f.Issues.RestockForReturn(new ReturnRestockDTO
        {
            ReturnEventId = returnEventId,
            Items = [new ReturnRestockItemDTO { TaskId = taskId, OrderItemId = orderItemId, DishName = "Coca", OriginalTaskQuantity = 10, ReturnQuantity = 4 }]
        }, default);

        // Another issue consumes 3 out of the 4 restocked cans leaving only 1
        await f.Issues.Create(new StockIssueWriteDTO
        {
            StockIssueId = Guid.NewGuid(),
            Reason = "Hao hut",
            Items = [new StockIssueLineDTO { IngredientId = coca.IngredientId, Quantity = 3m }]
        }, default);

        var error = await Assert.ThrowsAsync<InventoryException>(() => f.Issues.ReverseReturn(returnEventId, default));
        Assert.Equal(409, error.StatusCode);
    }

    private sealed class TestDb(DbContextOptions<InventoryDbContext> options) : InventoryDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<Ingredient>().Property(x => x.StockVersion).IsRowVersion().HasDefaultValue(new byte[8]);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly SqliteConnection connection = new("Data Source=:memory:");
        private readonly Clock clock = new();
        private readonly Access access = new();

        public InventoryDbContext Db { get; }
        public StockLotRepository Lots { get; }
        public StockIssueService Issues { get; }

        public Fixture()
        {
            connection.Open();
            Db = new TestDb(new DbContextOptionsBuilder<InventoryDbContext>().UseSqlite(connection).Options);
            Db.Database.EnsureCreated();
            Lots = new StockLotRepository(Db);
            Issues = new StockIssueService(
                new StockIssueRepository(Db),
                Lots,
                new IngredientRepository(Db),
                new InventoryTransaction(new UnitOfWork<InventoryDbContext>(Db)),
                access,
                clock);
        }

        public async Task<Ingredient> Ingredient(string name, string unit)
        {
            var ingredient = new Ingredient
            {
                IngredientId = Guid.NewGuid(),
                IngredientCode = Guid.NewGuid().ToString("N")[..12],
                IngredientName = name,
                BaseUnit = unit,
                LowStockThreshold = 1m,
                IsActive = true
            };
            Db.Ingredients.Add(ingredient);
            await Db.SaveChangesAsync();
            return ingredient;
        }

        public async Task<Guid> Lot(Ingredient ingredient, decimal quantity, DateOnly? expiry, int daysAgo, decimal? purchaseAmount = null)
        {
            var id = Guid.NewGuid();
            var time = clock.GetUtcNow().AddDays(daysAgo).UtcDateTime;
            Db.GoodsReceipts.Add(new GoodsReceipt
            {
                GoodsReceiptId = Guid.NewGuid(),
                ReceiptCode = Guid.NewGuid().ToString("N")[..12],
                Status = "Confirmed",
                CreatedByRef = access.Actor,
                CreatedAt = time,
                ConfirmAt = time,
                GoodsReceiptItems =
                [
                    new GoodsReceiptItem
                    {
                        GoodsReceiptItemId = id,
                        IngredientId = ingredient.IngredientId,
                        ReceivedQuantity = quantity,
                        PurchaseAmount = purchaseAmount,
                        ExpiryDate = expiry
                    }
                ]
            });
            ingredient.StockQuantity += quantity;
            Db.StockMovements.Add(new StockMovement
            {
                StockMovementId = Guid.NewGuid(),
                IngredientId = ingredient.IngredientId,
                GoodsReceiptItemId = id,
                QuantityChange = quantity,
                MovementType = "Receipt",
                CreatedAt = time
            });
            await Db.SaveChangesAsync();
            return id;
        }

        public void Dispose()
        {
            Db.Dispose();
            connection.Dispose();
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    private sealed class Access : IInventoryAccess
    {
        public Guid Actor { get; } = Guid.NewGuid();

        public Task<Guid> RequireAsync(string operation, CancellationToken ct)
        {
            return Task.FromResult(Actor);
        }
    }
}
