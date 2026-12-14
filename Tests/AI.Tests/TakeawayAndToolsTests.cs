using AI.BLL.Implements;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Exceptions;
using AI.Common.Settings;
using AI.Common.Text;
using Microsoft.Extensions.Options;
using Xunit;

namespace AI.Tests;

public sealed class TakeawayAndToolsTests
{
    [Fact]
    public async Task RecommendMenu_ReturningCustomer_PrioritizesFavoritesAndExcludesOutOfStock()
    {
        var restaurantId = Guid.NewGuid();
        var pho = Dish("Phở bò tái lăn đặc biệt", "Món chính", 65000, "DineIn", canOrder: true);
        var soldOut = Dish("Gỏi cuốn tôm thịt", "Khai vị", 45000, "DineIn", canOrder: false);
        var tea = Dish("Trà đào cam sả thanh nhiệt", "Đồ uống", 35000, "DineIn", canOrder: true);
        var bunCha = Dish("Bún chả nướng than hoa", "Món chính", 60000, "DineIn", canOrder: true);

        var stub = new StubContext(restaurantId, "DineIn", [pho, soldOut, tea, bunCha])
        {
            Insights = new PopularMenuContextDTO(
                [new PopularMenuItemDTO(bunCha.ItemId, 42, 20), new PopularMenuItemDTO(tea.ItemId, 35, 18)],
                [new PopularMenuItemDTO(soldOut.ItemId, 10, 5), new PopularMenuItemDTO(pho.ItemId, 8, 4)],
                true,
                "Nguyễn Văn An")
        };

        var options = Options.Create(TestSettings());
        var service = new RecommendationService(
            stub,
            stub,
            new MenuContextReader(stub, options),
            stub,
            options,
            TimeProvider.System,
            stub);

        var guest = new GuestContext(Guid.NewGuid(), new string('a', 64));
        var result = await service.RecommendMenu(new MenuRecommendationRequestDTO(guest, 3), CancellationToken.None);

        Assert.True(result.IsPersonalized);
        Assert.Equal("Nguyễn Văn An", result.CustomerName);
        Assert.Contains("Nguyễn Văn An", result.Headline);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal(pho.ItemId, result.Items[0].Item.ItemId);
        Assert.Equal("customer_favorite", result.Items[0].Source);
        Assert.Equal("Món tủ của bạn", result.Items[0].Badge);
        Assert.DoesNotContain(result.Items, item => item.Item.ItemId == soldOut.ItemId);
    }

    [Fact]
    public async Task RecommendMenu_TakeawayWalkIn_ReadsTakeawayChannelAndBestSellers()
    {
        var restaurantId = Guid.NewGuid();
        var pho = Dish("Phở bò tái lăn đặc biệt", "Món chính", 65000, "Takeaway", canOrder: true);
        var tea = Dish("Trà sen vàng kem cheese", "Đồ uống", 40000, "Takeaway", canOrder: true);

        var stub = new StubContext(restaurantId, "Takeaway", [pho, tea])
        {
            Insights = new PopularMenuContextDTO(
                [new PopularMenuItemDTO(pho.ItemId, 50, 25), new PopularMenuItemDTO(tea.ItemId, 30, 15)],
                [],
                false,
                null)
        };

        var options = Options.Create(TestSettings());
        var service = new RecommendationService(
            stub,
            stub,
            new MenuContextReader(stub, options),
            stub,
            options,
            TimeProvider.System,
            stub);

        var takeawayGuest = new GuestContext(Guid.Empty, string.Empty)
        {
            RestaurantId = restaurantId
        };
        var result = await service.RecommendMenu(new MenuRecommendationRequestDTO(takeawayGuest, 4), CancellationToken.None);

        Assert.False(result.IsPersonalized);
        Assert.Equal("Takeaway", stub.LastMenuChannel);
        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, item => Assert.Equal("best_seller", item.Source));
    }

    [Fact]
    public async Task RecommendMenu_LimitAboveSix_ThrowsBadRequest()
    {
        var restaurantId = Guid.NewGuid();
        var stub = new StubContext(restaurantId, "Takeaway", []);
        var options = Options.Create(TestSettings());
        var service = new RecommendationService(stub, stub, new MenuContextReader(stub, options), stub, options, TimeProvider.System, stub);

        var takeawayGuest = new GuestContext(Guid.Empty, string.Empty)
        {
            RestaurantId = restaurantId
        };

        var error = await Assert.ThrowsAsync<AIException>(() =>
            service.RecommendMenu(new MenuRecommendationRequestDTO(takeawayGuest, 7), CancellationToken.None));
        Assert.Equal(400, error.StatusCode);
    }

    [Fact]
    public async Task GenerateDishDescription_UsesModelWhenAvailable_AndFallsBackWhenNull()
    {
        var withModel = new AssistantToolsService(TimeProvider.System, new FakeToolsModel
        {
            DescriptionResult = ("Phở bò tái lăn thơm ngậy mùi tỏi phi, thịt bò mềm ngọt hòa quyện nước dùng ninh xương đậm vị.", "Đậm đà chuẩn vị")
        });

        var aiReply = await withModel.GenerateDishDescription(
            new DishDescriptionRequestDTO("Phở bò tái lăn", "Món chính", ["Thịt bò Úc", "Bánh phở tươi"]),
            CancellationToken.None);
        Assert.True(aiReply.GeneratedByAi);
        Assert.Equal("Đậm đà chuẩn vị", aiReply.ShortTag);
        Assert.Contains("Phở bò tái lăn", aiReply.Description);

        var fallbackService = new AssistantToolsService(TimeProvider.System, new FakeToolsModel());
        var fallbackReply = await fallbackService.GenerateDishDescription(
            new DishDescriptionRequestDTO("Gỏi cuốn tôm thịt", "Khai vị", ["Tôm sú", "Thịt ba chỉ", "Rau sống"]),
            CancellationToken.None);
        Assert.False(fallbackReply.GeneratedByAi);
        Assert.Contains("Tôm sú", fallbackReply.Description);
    }

    [Fact]
    public async Task GenerateDishDescription_EmptyItemName_ThrowsBadRequest()
    {
        var service = new AssistantToolsService(TimeProvider.System);
        var error = await Assert.ThrowsAsync<AIException>(() =>
            service.GenerateDishDescription(new DishDescriptionRequestDTO(" ", "Món chính", []), CancellationToken.None));
        Assert.Equal(400, error.StatusCode);
    }

    [Fact]
    public async Task AnalyzeReport_Fallback_SummarizesPeakHoursAndTopDishes()
    {
        var service = new AssistantToolsService(TimeProvider.System, new FakeToolsModel());
        var request = new ReportInsightsRequestDTO(
            Guid.NewGuid(),
            "2026-12-01",
            "2026-12-14",
            25_000_000m,
            120,
            20_000_000m,
            5_000_000m,
            [
                new HourlyTrafficMetricDTO(12, "12:00 - 13:00", 42, 8_500_000m),
                new HourlyTrafficMetricDTO(19, "19:00 - 20:00", 51, 11_200_000m),
                new HourlyTrafficMetricDTO(15, "15:00 - 16:00", 5, 800_000m)
            ],
            [
                new TopDishMetricDTO("Phở bò tái lăn đặc biệt", 95, 6_175_000m, 3_500_000m)
            ]);

        var reply = await service.AnalyzeReport(request, CancellationToken.None);

        Assert.False(reply.GeneratedByAi);
        Assert.Contains("19:00 - 20:00", reply.PeakHoursSummary);
        Assert.Contains("12:00 - 13:00", reply.PeakHoursSummary);
        Assert.NotEmpty(reply.Highlights);
        Assert.NotEmpty(reply.Recommendations);
    }

    [Fact]
    public async Task AnalyzeReport_WithModel_ReturnsAiGeneratedInsights()
    {
        var service = new AssistantToolsService(TimeProvider.System, new FakeToolsModel
        {
            ReportResult = (
                "Doanh thu tăng trưởng ổn định với 2 khung giờ cao điểm rõ rệt.",
                "Đông khách nhất vào 12:00 - 13:00 và 19:00 - 20:00.",
                ["Khung giờ tối đóng góp 45% đơn hàng."],
                ["Bổ sung thêm đầu bếp bếp nóng trước 18:30."])
        });

        var request = new ReportInsightsRequestDTO(
            Guid.NewGuid(),
            "2026-12-01",
            "2026-12-14",
            10_000_000m,
            40,
            8_000_000m,
            2_000_000m,
            [],
            []);

        var reply = await service.AnalyzeReport(request, CancellationToken.None);

        Assert.True(reply.GeneratedByAi);
        Assert.Equal("Đông khách nhất vào 12:00 - 13:00 và 19:00 - 20:00.", reply.PeakHoursSummary);
        Assert.Single(reply.Recommendations);
    }

    [Fact]
    public async Task GenerateDishDescription_EnglishModelOutput_FallsBackToVietnamese()
    {
        var service = new AssistantToolsService(TimeProvider.System, new FakeToolsModel
        {
            DescriptionResult = (
                "Experience the bold richness of traditional Vietnamese coffee balanced with fresh pasteurized milk. Served over ice for a refreshing, authentic Saigon-style caffeine kick.",
                "Classic Saigon Coffee")
        });

        var reply = await service.GenerateDishDescription(
            new DishDescriptionRequestDTO("Cà phê sữa đá Sài Gòn", "Đồ uống & Trà hoa quả", ["Cà phê rang xay", "Sữa đặc"]),
            CancellationToken.None);

        Assert.False(reply.GeneratedByAi);
        Assert.True(VietnameseTextGuard.IsVietnameseText(reply.Description));
        Assert.True(VietnameseTextGuard.IsVietnameseTag(reply.ShortTag));
        Assert.Contains("Cà phê sữa đá Sài Gòn", reply.Description);
        Assert.DoesNotContain("Experience", reply.Description);
    }

    [Fact]
    public async Task AnalyzeReport_EnglishModelOutput_FallsBackToVietnamese()
    {
        var service = new AssistantToolsService(TimeProvider.System, new FakeToolsModel
        {
            ReportResult = (
                "Overall restaurant revenue was strong with steady customer orders throughout the day.",
                "Peak hours occurred between 19:00 and 20:00 with highest order volume.",
                ["Total sales reached 25 million VND from 120 paid orders."],
                ["Increase kitchen staffing during peak evening hours."])
        });

        var request = new ReportInsightsRequestDTO(
            Guid.NewGuid(),
            "2026-12-01",
            "2026-12-14",
            25_000_000m,
            120,
            20_000_000m,
            5_000_000m,
            [new HourlyTrafficMetricDTO(19, "19:00 - 20:00", 51, 11_200_000m)],
            [new TopDishMetricDTO("Phở bò tái lăn đặc biệt", 95, 6_175_000m, 3_500_000m)]);

        var reply = await service.AnalyzeReport(request, CancellationToken.None);

        Assert.False(reply.GeneratedByAi);
        Assert.True(VietnameseTextGuard.IsVietnameseText(reply.Summary));
        Assert.True(VietnameseTextGuard.IsVietnameseText(reply.PeakHoursSummary));
        Assert.All(reply.Highlights, item => Assert.True(VietnameseTextGuard.IsVietnameseText(item)));
        Assert.All(reply.Recommendations, item => Assert.True(VietnameseTextGuard.IsVietnameseText(item)));
        Assert.DoesNotContain("Overall", reply.Summary);
    }

    private static AISettings TestSettings()
    {
        return new AISettings
        {
            Channel = "DineIn",
            DuplicatePolicy = "ItemId",
            MaximumMenuItems = 200,
            MenuPageSize = 50,
            MaximumSuggestions = 3,
            ModelCandidateCount = 8
        };
    }

    private static MenuItemDTO Dish(string name, string category, decimal price, string channel, bool canOrder)
    {
        return new MenuItemDTO
        {
            ItemId = Guid.NewGuid(),
            CategoryId = Guid.NewGuid(),
            ItemName = name,
            CategoryName = category,
            Price = price,
            PriceId = Guid.NewGuid(),
            Availability = canOrder ? "Available" : "OutOfStock",
            CanOrder = canOrder,
            Channel = channel,
            EvaluatedAt = DateTimeOffset.UtcNow
        };
    }

    private sealed class FakeToolsModel : IAssistantToolsModelClient
    {
        public (string Description, string ShortTag)? DescriptionResult { get; set; }

        public (string Summary, string PeakHoursSummary, IReadOnlyList<string> Highlights, IReadOnlyList<string> Recommendations)? ReportResult { get; set; }

        public Task<(string Description, string ShortTag)?> GenerateDishDescriptionAsync(DishDescriptionRequestDTO request, CancellationToken ct)
        {
            return Task.FromResult(DescriptionResult);
        }

        public Task<(string Summary, string PeakHoursSummary, IReadOnlyList<string> Highlights, IReadOnlyList<string> Recommendations)?> AnalyzeReportAsync(
            ReportInsightsRequestDTO request,
            CancellationToken ct)
        {
            return Task.FromResult(ReportResult);
        }
    }

    private sealed class StubContext(Guid restaurantId, string expectedChannel, IReadOnlyList<MenuItemDTO> menu)
        : IGuestAccessClient, ICatalogMenuClient, ICartClient, IAssistantModelClient, IPopularMenuClient
    {
        public PopularMenuContextDTO Insights { get; set; } = new([], [], false, null);

        public string? LastMenuChannel { get; private set; }

        public Task<VerifiedGuest> VerifyAsync(GuestContext guest, CancellationToken ct)
        {
            return Task.FromResult(new VerifiedGuest(guest.TableSessionId, Guid.Empty, restaurantId, DateTimeOffset.UtcNow.AddHours(1))
            {
                CustomerId = Insights.IsCustomerAuthenticated ? Guid.NewGuid() : null,
                CustomerName = Insights.CustomerName
            });
        }

        public Task<MenuPageDTO> GetAllAsync(GuestContext guest, Guid reqRestaurantId, string channel, int page, int pageSize, CancellationToken ct)
        {
            LastMenuChannel = channel;
            Assert.Equal(expectedChannel, channel);
            return Task.FromResult(new MenuPageDTO(menu, menu.Count));
        }

        public Task<MenuItemDTO?> GetByIdAsync(GuestContext guest, Guid reqRestaurantId, string channel, Guid itemId, CancellationToken ct)
        {
            return Task.FromResult(menu.FirstOrDefault(item => item.ItemId == itemId));
        }

        public Task<CartContextDTO> GetByIdAsync(GuestContext guest, Guid reqRestaurantId, Guid cartId, CancellationToken ct)
        {
            return Task.FromResult(new CartContextDTO(cartId, guest.TableSessionId, restaurantId, DateTimeOffset.UtcNow.AddHours(1), "v1", []));
        }

        public Task<ChatPlanDTO> ChatAsync(ChatModelRequestDTO request, CancellationToken ct)
        {
            return Task.FromResult(new ChatPlanDTO());
        }

        public Task<IReadOnlyList<ModelSuggestionDTO>> RecommendAsync(RecommendationModelRequestDTO request, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyList<ModelSuggestionDTO>>([]);
        }

        public Task<bool> IsReadyAsync(CancellationToken ct)
        {
            return Task.FromResult(true);
        }

        public Task<PopularMenuContextDTO> GetMenuInsightsAsync(GuestContext guest, VerifiedGuest verifiedGuest, int limit, int days, CancellationToken ct)
        {
            return Task.FromResult(Insights);
        }
    }
}
