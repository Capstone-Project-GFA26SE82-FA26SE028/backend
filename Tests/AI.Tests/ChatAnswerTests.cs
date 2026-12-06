using AI.Common.DTOs;
using AI.Common.Exceptions;

namespace AI.Tests;

public sealed class ChatAnswerTests
{
    [Theory]
    [InlineData("Xin chào")]
    [InlineData("Cảm ơn bạn")]
    [InlineData("Hello")]
    public async Task SmallTalkDoesNotSendMenuOrCallTheModel(string question)
    {
        var context = new AssistantTestContext();
        context.AfterMenuRead = () => throw new InvalidOperationException("Small talk must not read the menu.");
        var response = await context.Chat().Chat(context.Question(question), default);
        Assert.NotEmpty(response.Answer);
        Assert.Empty(response.Items);
        Assert.Equal(0, context.ModelCalls);
    }

    [Fact]
    public async Task DescriptionAndAvailabilityAnswerDifferentQuestionsWithFreshCatalogData()
    {
        var context = new AssistantTestContext();
        context.Refresh = id =>
        {
            var item = context.Menu.Single(item => item.ItemId == id);
            item.Description = "Steamed rice served with sliced beef.";
            item.CanOrder = false;
            item.Availability = "OutOfStock";
            return item;
        };
        var description = await context.Chat().Chat(context.Question("Describe Beef rice"), default);
        var availability = await context.Chat().Chat(context.Question("Is Beef rice available?"), default);
        Assert.Contains("Steamed rice served with sliced beef.", description.Answer);
        Assert.Contains("Main dishes", description.Answer);
        Assert.Contains("Not currently available", availability.Answer);
        Assert.DoesNotContain("Steamed rice", availability.Answer);
        Assert.NotEqual(description.Answer, availability.Answer);
        Assert.Equal(0, context.ModelCalls);
        Assert.Equal(4, context.GuestReads);
    }

    [Theory]
    [InlineData("So sánh giá Beef rice và Lemon tea")]
    [InlineData("Beef rice và Lemon tea món nào rẻ hơn?")]
    public async Task ComparisonUsesRefreshedPricesRatherThanModelMath(string question)
    {
        var context = new AssistantTestContext();
        context.Refresh = id =>
        {
            var item = context.Menu.Single(item => item.ItemId == id);
            item.Price = item.ItemName == "Beef rice" ? 50000 : 18000;
            return item;
        };
        var response = await context.Chat().Chat(context.Question(question), default);
        Assert.Contains("32.000", response.Answer);
        Assert.Equal(2, response.Items.Count);
        Assert.Equal(0, context.ModelCalls);
    }

    [Fact]
    public async Task MissingDescriptionIsReportedRatherThanInvented()
    {
        var context = new AssistantTestContext();
        var response = await context.Chat().Chat(context.Question("Mô tả Beef rice"), default);
        Assert.Contains("chưa bổ sung mô tả", response.Answer);
        Assert.Equal(0, context.ModelCalls);
    }

    [Theory]
    [InlineData("Describe Beef rice")]
    [InlineData("Is Beef rice available?")]
    public async Task NewDirectRoutesRejectAccessRevokedDuringCatalogRead(string question)
    {
        var context = new AssistantTestContext();
        context.AfterMenuRead = () => context.DenyGuest = true;
        var error = await Assert.ThrowsAsync<AIException>(() => context.Chat().Chat(context.Question(question), default));
        Assert.Equal(401, error.StatusCode);
    }

    [Fact]
    public async Task AlternativesDoNotRepeatPreviousSuggestionsEvenWhenModelReturnsSameKeys()
    {
        var context = new AssistantTestContext
        {
            Plan = new ChatPlanDTO { Intent = "recommendation", RecommendationKeys = ["m0"] }
        };
        var first = await context.Chat().Chat(context.Question("Gợi ý một món"), default);
        var previous = Assert.Single(first.Items);
        var next = await context.Chat().Chat(context.Question("Gợi ý món khác") with
        {
            ConversationContext = first.ConversationContext
        }, default);
        Assert.NotEmpty(next.Items);
        Assert.DoesNotContain(next.Items, item => item.ItemId == previous.ItemId);
    }

    [Fact]
    public async Task SmallTalkWithLegacyHistoryKeepsTheAllergyRestriction()
    {
        var context = new AssistantTestContext
        {
            Plan = new ChatPlanDTO { Intent = "greeting", Language = "vi" }
        };
        var thanks = await context.Chat().Chat(context.Question("Cảm ơn") with
        {
            History = [new ConversationTurn("user", "Tôi bị dị ứng đậu phộng")]
        }, default);
        context.Plan = new ChatPlanDTO { Intent = "recommendation", RecommendationKeys = ["m0"] };
        var next = await context.Chat().Chat(context.Question("Gợi ý món cho mình") with
        {
            ConversationContext = thanks.ConversationContext
        }, default);
        Assert.Empty(next.Items);
        Assert.Contains("hỏi nhân viên", next.Answer);
    }
}
