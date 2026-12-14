using AI.BLL.Implements;
using AI.Common.DTOs;
using Microsoft.Extensions.Options;

namespace AI.Tests;

public sealed class MenuCandidateTests
{
    [Theory]
    [InlineData("cho minh nuoc gi")]
    [InlineData("Có đồ uống gì?")]
    [InlineData("What drinks can I order?")]
    public void RelevantDrinksSurviveTheCandidateLimitInsteadOfSendingTheFirstMenuRows(string question)
    {
        var context = new AssistantTestContext();
        context.Settings.ModelCandidateCount = 1;
        var items = Enumerable.Range(0, 10).Select(index => new MenuItemDTO
        {
            ItemId = Guid.Parse($"00000000-0000-0000-0000-{index + 1:000000000000}"),
            ItemName = "Cơm bò " + index,
            CategoryName = "Món chính"
        }).ToList();
        var tea = new MenuItemDTO
        {
            ItemId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"),
            ItemName = "Trà sen",
            CategoryName = "Đồ uống"
        };
        items.Add(tea);
        var reader = new MenuContextReader(context, Options.Create(context.Settings));
        Assert.Equal(tea.ItemId, Assert.Single(reader.Candidates(items, question)).ItemId);
    }
}
