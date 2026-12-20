using AI.BLL.Interfaces;
using AI.Common.DTOs;

namespace AI.Tests;

public sealed class RestaurantChatTests
{
    private static readonly DateTimeOffset CurrentUtc = new(2026, 12, 20, 18, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Hôm nay là ngày mấy?", "21/12/2026 01:30")]
    [InlineData("Giờ UTC là mấy giờ?", "20/12/2026 18:30")]
    [InlineData("Nhà hàng đang mở cửa không?", "hiện đang mở cửa")]
    [InlineData("Giờ mở cửa của nhà hàng?", "01:00–03:00")]
    [InlineData("Giờ mở cửa theo UTC?", "20/12/2026 18:00–20/12/2026 20:00")]
    [InlineData("Nhà hàng ở đâu?", "Đường Nguyễn Huệ")]
    [InlineData("Quán mình ở đâu vậy?", "Đường Nguyễn Huệ")]
    [InlineData("Chợ Hiệp Thành du toibquan1 bao nhiêu km", "chưa có dữ liệu tuyến đường")]
    [InlineData("Chỉ đường đến nhà hàng giúp mình", "Đường Nguyễn Huệ")]
    [InlineData("Hotline của quán?", "02812345678")]
    [InlineData("Hiện tại đang mùa j?", "chưa có thông tin xác nhận về mùa")]
    [InlineData("Hôm nay mấy giờ nhà hàng đóng cửa?", "Giờ mở cửa hôm nay là 01:00–03:00")]
    public async Task AnswersKnownFactsFromRestaurantClockAndProfile(string question, string expected)
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        var restaurant = new RestaurantClient();

        var result = await context.Chat(clock: new FixedClock(), restaurantClient: restaurant)
            .Chat(context.Question(question), default);

        Assert.Contains(expected, result.Answer);
        Assert.Empty(result.Items);
        Assert.Equal(0, context.ModelCalls);
        Assert.Equal(context.RestaurantId, restaurant.RequestedId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PassesRestaurantProfileAndBothTimesToModel(bool naturalReply)
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = naturalReply;
        var restaurant = new RestaurantClient();

        await context.Chat(clock: new FixedClock(), restaurantClient: restaurant)
            .Chat(context.Question(), default);

        var data = Assert.IsType<RestaurantChatContextDTO>(context.ChatModelRequest!.RestaurantContext);
        Assert.Equal(CurrentUtc, data.UtcNow);
        Assert.Equal(TimeSpan.FromHours(7), data.LocalNow!.Value.Offset);
        Assert.Equal(21, data.LocalNow.Value.Day);
        Assert.Equal("DineLink", data.Restaurant!.Name);
        Assert.True(data.IsOpen);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 18, 0, 0, TimeSpan.Zero),
            data.TodayOpeningWindowUtc!.OpensAtUtc);
    }

    [Fact]
    public async Task NaturalRestaurantIntentDiscardsModelDishSuggestions()
    {
        var context = new AssistantTestContext
        {
            Plan = new ChatPlanDTO
            {
                Intent = "restaurant",
                Reply = "Bạn có thể thử Beef rice nhé.",
                RecommendationKeys = ["m0"],
                InformationKeys = ["m1"]
            }
        };
        context.Settings.NaturalReply = true;

        var result = await context.Chat().Chat(context.Question("Cho mình hỏi chỗ gửi xe với"), default);

        Assert.Empty(result.Items);
        Assert.DoesNotContain("Beef rice", result.Answer);
        Assert.Equal(1, context.ModelCalls);
    }

    [Fact]
    public async Task MissingRestaurantProfileFallsBackToExplicitUtc()
    {
        var context = new AssistantTestContext();

        var result = await context.Chat(clock: new FixedClock())
            .Chat(context.Question("Hôm nay là ngày mấy?"), default);

        Assert.Contains("20/12/2026 18:30 (UTC)", result.Answer);
        Assert.Empty(result.Items);
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return CurrentUtc;
        }
    }

    private sealed class RestaurantClient : IRestaurantChatClient
    {
        public Guid RequestedId { get; private set; }

        public Task<RestaurantChatProfile?> ReadAsync(Guid restaurantId, CancellationToken ct)
        {
            RequestedId = restaurantId;
            return Task.FromResult<RestaurantChatProfile?>(new RestaurantChatProfile(
                "DineLink", "Đường Nguyễn Huệ", "02812345678", "Asia/Ho_Chi_Minh",
                [new RestaurantOpeningHour(DayOfWeek.Monday, new TimeOnly(1, 0), new TimeOnly(3, 0))]));
        }
    }
}
