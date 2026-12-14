using AI.Common.DTOs;
using AI.Common.Exceptions;

namespace AI.Tests;

public sealed class RecommendationServiceTests
{
    [Fact]
    public async Task RealCartExcludesEveryVariantOfSameItemAndRechecksPrice()
    {
        var context = new AssistantTestContext();
        context.Cart = context.Cart with { Items = [new CartLineDTO(context.Menu[0].ItemId, 1), new CartLineDTO(context.Menu[0].ItemId, 2)] };
        context.Menu[1].RequiresOptionSelection = true;
        context.AfterModel = () => context.Menu[1].Price = 18000;
        var result = await context.Recommendations().Recommend(context.Request(), default);
        Assert.Equal(2, context.CartReads);
        Assert.Equal(2, result.Items.Count);
        Assert.DoesNotContain(result.Items, item => item.Item.ItemId == context.Menu[0].ItemId);
        Assert.DoesNotContain(context.ModelRequest!.Candidates, item => item.Name == "Beef rice");
        Assert.Equal(18000, result.Items.Single(item => item.Item.ItemId == context.Menu[1].ItemId).Item.Price);
        Assert.True(result.Items.Single(item => item.Item.ItemId == context.Menu[1].ItemId).Item.RequiresOptionSelection);
    }

    [Fact]
    public async Task ChangedCartRequiresFreshSuggestions()
    {
        var context = new AssistantTestContext();
        context.AfterModel = () => context.Cart = context.Cart with { Version = "v2" };
        var error = await Assert.ThrowsAsync<AIException>(() => context.Recommendations().Recommend(context.Request(), default));
        Assert.Equal(409, error.StatusCode);
    }

    [Fact]
    public async Task OnlyOrderableCandidatesReachTheModelAndFreshAvailabilityWins()
    {
        var context = new AssistantTestContext();
        context.Menu[2].CanOrder = false;
        context.AfterModel = () => context.Menu[1].CanOrder = false;
        var result = await context.Recommendations().Recommend(context.Request(), default);
        Assert.Single(context.ModelRequest!.Candidates);
        Assert.Empty(result.Items);
    }

    [Theory]
    [InlineData("unknown", "A suggested accompaniment to your current selection.")]
    [InlineData("m0", "Guaranteed allergy-safe and free")]
    public async Task InvalidModelSelectionOrClaimsAreRejected(string key, string reason)
    {
        var context = new AssistantTestContext
        {
            ForcedSuggestions = [new ModelSuggestionDTO { Key = key, Reason = reason }]
        };
        var error = await Assert.ThrowsAsync<AIException>(() => context.Recommendations().Recommend(context.Request(), default));
        Assert.Equal(502, error.StatusCode);
    }

    [Fact]
    public async Task DuplicateModelSuggestionsAreRejected()
    {
        var choice = new ModelSuggestionDTO { Key = "m0", Reason = RecommendationReasons.Allowed[0] };
        var context = new AssistantTestContext { ForcedSuggestions = [choice, choice] };
        var error = await Assert.ThrowsAsync<AIException>(() => context.Recommendations().Recommend(context.Request(), default));
        Assert.Equal(502, error.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task RequestLimitIsBounded(int limit)
    {
        var context = new AssistantTestContext();
        var error = await Assert.ThrowsAsync<AIException>(() => context.Recommendations().Recommend(context.Request(limit), default));
        Assert.Equal(400, error.StatusCode);
    }

    [Fact]
    public async Task EmptyCartDoesNotCallModel()
    {
        var context = new AssistantTestContext();
        context.Cart = context.Cart with { Items = [] };
        var result = await context.Recommendations().Recommend(context.Request(), default);
        Assert.Empty(result.Items);
        Assert.Equal(0, context.ModelCalls);
    }

    [Fact]
    public async Task CartFromAnotherSessionIsRejected()
    {
        var context = new AssistantTestContext();
        context.Cart = context.Cart with { TableSessionId = Guid.NewGuid() };
        var error = await Assert.ThrowsAsync<AIException>(() => context.Recommendations().Recommend(context.Request(), default));
        Assert.Equal(503, error.StatusCode);
        Assert.Equal(0, context.ModelCalls);
    }

    [Fact]
    public async Task CartFromAnotherRestaurantIsRejectedEvenWhenSessionMatches()
    {
        var context = new AssistantTestContext();
        context.Cart = context.Cart with { RestaurantId = Guid.NewGuid() };
        var error = await Assert.ThrowsAsync<AIException>(() => context.Recommendations().Recommend(context.Request(), default));
        Assert.Equal(503, error.StatusCode);
        Assert.Equal(0, context.ModelCalls);
    }

    [Fact]
    public async Task RecommendationsUseControlledVietnameseMessagesAndReasons()
    {
        var context = new AssistantTestContext();
        var result = await context.Recommendations().Recommend(context.Request(), default);
        Assert.Contains("Bạn có thể thêm", result.Message);
        Assert.All(result.Items, item => Assert.Contains(item.Reason, RecommendationReasons.Allowed));
        Assert.All(result.Items, item => Assert.DoesNotContain("suggest", item.Reason, StringComparison.OrdinalIgnoreCase));
        context.Cart = context.Cart with { Items = [] };
        var empty = await context.Recommendations().Recommend(context.Request(), default);
        Assert.Contains("Bạn hãy thêm món", empty.Message);
    }

    [Fact]
    public async Task ExpiredCartIsRejected()
    {
        var context = new AssistantTestContext();
        context.Cart = context.Cart with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var error = await Assert.ThrowsAsync<AIException>(() => context.Recommendations().Recommend(context.Request(), default));
        Assert.Equal(409, error.StatusCode);
    }

    [Fact]
    public async Task RepeatedRefreshOnSameCartVersionRotatesToFreshDishesAndWrapsCleanly()
    {
        var context = new AssistantTestContext();
        context.Menu.Clear();
        var cartDrink = NewDish("Trà sen vàng kem cheese", "Đồ uống", 40000);
        var main1 = NewDish("Bún chả nướng than hoa", "Món chính", 60000);
        var main2 = NewDish("Phở bò tái lăn đặc biệt", "Món chính", 65000);
        var starter1 = NewDish("Gỏi cuốn tôm thịt", "Khai vị", 45000);
        var starter2 = NewDish("Nem rán Hà Nội", "Khai vị", 55000);
        var dessert1 = NewDish("Chè hạt sen long nhãn", "Tráng miệng", 35000);
        var dessert2 = NewDish("Kem dừa Côn Đảo", "Tráng miệng", 35000);
        context.Menu.AddRange([cartDrink, main1, main2, starter1, starter2, dessert1, dessert2]);
        context.Cart = context.Cart with
        {
            Items = [new CartLineDTO(cartDrink.ItemId, 1)],
            Version = "v1"
        };

        var options = Microsoft.Extensions.Options.Options.Create(context.Settings);
        var history = new AI.BLL.Implements.CartRecommendationHistory(TimeProvider.System);
        var service = new AI.BLL.Implements.RecommendationService(
            context,
            context,
            new AI.BLL.Implements.MenuContextReader(context, options),
            context,
            options,
            TimeProvider.System,
            null,
            history);

        var first = await service.Recommend(context.Request(3), default);
        var second = await service.Recommend(context.Request(3), default);
        var third = await service.Recommend(context.Request(3), default);

        var firstIds = first.Items.Select(item => item.Item.ItemId).ToHashSet();
        var secondIds = second.Items.Select(item => item.Item.ItemId).ToHashSet();
        var thirdIds = third.Items.Select(item => item.Item.ItemId).ToHashSet();

        Assert.Equal(3, firstIds.Count);
        Assert.Equal(3, secondIds.Count);
        Assert.Equal(3, thirdIds.Count);
        Assert.Empty(firstIds.Intersect(secondIds));
        Assert.Empty(secondIds.Intersect(thirdIds));
        Assert.Equal(firstIds, thirdIds);

        context.Cart = context.Cart with
        {
            Version = "v2"
        };
        var afterCartChange = await service.Recommend(context.Request(3), default);
        var afterChangeIds = afterCartChange.Items.Select(item => item.Item.ItemId).ToHashSet();
        Assert.Equal(firstIds, afterChangeIds);
    }

    [Fact]
    public async Task ExplicitExcludeItemIdsExcludesSuppliedDishesAndFallsBackWhenExhausted()
    {
        var context = new AssistantTestContext();
        context.Menu.Clear();
        var cartDrink = NewDish("Trà đào cam sả", "Đồ uống", 35000);
        var main1 = NewDish("Bún chả", "Món chính", 60000);
        var main2 = NewDish("Phở bò", "Món chính", 65000);
        var starter1 = NewDish("Gỏi cuốn", "Khai vị", 45000);
        context.Menu.AddRange([cartDrink, main1, main2, starter1]);
        context.Cart = context.Cart with
        {
            Items = [new CartLineDTO(cartDrink.ItemId, 1)]
        };

        var excludedRequest = new RecommendationRequestDTO(context.Guest, context.Cart.CartId, 2, [main1.ItemId, starter1.ItemId]);
        var freshResult = await context.Recommendations().Recommend(excludedRequest, default);
        var singleFresh = Assert.Single(freshResult.Items);
        Assert.Equal(main2.ItemId, singleFresh.Item.ItemId);

        var allExcludedRequest = new RecommendationRequestDTO(context.Guest, context.Cart.CartId, 2, [main1.ItemId, main2.ItemId, starter1.ItemId]);
        var fallbackResult = await context.Recommendations().Recommend(allExcludedRequest, default);
        Assert.NotEmpty(fallbackResult.Items);
        Assert.DoesNotContain(fallbackResult.Items, item => item.Item.ItemId == cartDrink.ItemId);
    }

    private static MenuItemDTO NewDish(string name, string category, decimal price)
    {
        return new MenuItemDTO
        {
            ItemId = Guid.NewGuid(),
            CategoryId = Guid.NewGuid(),
            ItemName = name,
            CategoryName = category,
            Price = price,
            PriceId = Guid.NewGuid(),
            Availability = "Available",
            CanOrder = true,
            Channel = "DineIn",
            EvaluatedAt = DateTimeOffset.UtcNow
        };
    }
}
