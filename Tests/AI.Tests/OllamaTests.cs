using System.Net;
using System.Text;
using System.Text.Json;
using AI.API.Clients;
using AI.API.Extensions;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Settings;
using AI.Common.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AI.Tests;

public sealed class OllamaTests
{
    [Fact]
    public void OllamaProviderRegistersOllamaClientAndAllowsHigherConcurrency()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddAssistant(ConfigurationTests.Configuration(
            ("AI:Provider", "Ollama"),
            ("AI:NaturalReply", "true"),
            ("AI:MaximumConcurrentInferences", "4"),
            ("AI:ModelCandidateCount", "20"),
            ("Ollama:Endpoint", "http://ollama:11434"),
            ("Ollama:Model", "qwen2.5:7b")));

        using var provider = services.BuildServiceProvider();
        var limits = provider.GetRequiredService<IOptions<AISettings>>().Value;
        Assert.Equal("Ollama", limits.Provider);
        Assert.True(limits.NaturalReply);
        Assert.Equal(4, limits.MaximumConcurrentInferences);
        Assert.Equal(20, limits.ModelCandidateCount);

        using var scope = provider.CreateScope();
        Assert.IsType<OllamaModelClient>(scope.ServiceProvider.GetRequiredService<IAssistantModelClient>());
        Assert.IsType<OllamaModelClient>(scope.ServiceProvider.GetRequiredService<IModelStatusProvider>());
    }

    [Fact]
    public async Task OllamaChatUsesNaturalReplySchemaAndParsesReply()
    {
        var context = new AssistantTestContext();
        context.Settings.Provider = "Ollama";
        context.Settings.NaturalReply = true;
        var ollamaSettings = CreateOllamaSettings();
        using var capacity = new ModelCapacity(Options.Create(context.Settings));
        using var http = CreateHttp(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/chat", request.RequestUri!.PathAndQuery);
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(body);
            Assert.Equal("qwen2.5:7b", json.RootElement.GetProperty("model").GetString());
            Assert.False(json.RootElement.GetProperty("stream").GetBoolean());
            Assert.True(json.RootElement.GetProperty("format").GetProperty("properties").TryGetProperty("reply", out _));
            return CreateOllamaChatResponse(new
            {
                reply = "Chào bạn! Nếu thích ăn nhẹ bụng bạn có thể thử Cơm bò và thêm một ly Trà chanh mát lạnh nhé.",
                intent = "recommendation",
                language = "vi",
                preference = "light",
                needsFoodVerification = false,
                rememberFoodRestriction = false,
                informationKeys = Array.Empty<string>(),
                recommendationKeys = new[] { "m0", "m1" },
                maximumPrice = (decimal?)null
            });
        });

        var client = new OllamaModelClient(http, capacity, Options.Create(ollamaSettings), Options.Create(context.Settings), NullLogger<OllamaModelClient>.Instance);
        var plan = await client.ChatAsync(new ChatModelRequestDTO(
            "Chào bạn, gợi ý giúp mình món nhẹ bụng",
            [],
            [
                new ModelItemDTO("m0", "Beef rice", "Main dishes", null, 45000, true),
                new ModelItemDTO("m1", "Lemon tea", "Drinks", null, 15000, true)
            ]), default);

        Assert.Contains("Cơm bò", plan.Reply);
        Assert.Equal(["m0", "m1"], plan.RecommendationKeys);
    }

    [Fact]
    public async Task OllamaRecommendMapsReasonsAndIgnoresInvalidKeys()
    {
        var context = new AssistantTestContext();
        using var capacity = new ModelCapacity(Options.Create(context.Settings));
        using var http = CreateHttp((_, _) => Task.FromResult(CreateOllamaChatResponse(new
        {
            suggestions = new[]
            {
                new { key = "m0", reason = "side" },
                new { key = "m0", reason = "extra" },
                new { key = "invalid", reason = "cart" }
            }
        })));

        var client = new OllamaModelClient(http, capacity, Options.Create(CreateOllamaSettings()), Options.Create(context.Settings), NullLogger<OllamaModelClient>.Instance);
        var result = await client.RecommendAsync(
            new RecommendationModelRequestDTO([], [new ModelItemDTO("m0", "Lemon tea", "Drinks", null, 15000, true)], 2),
            default);

        var suggestion = Assert.Single(result);
        Assert.Equal("m0", suggestion.Key);
        Assert.Equal(RecommendationReasons.Allowed[0], suggestion.Reason);
    }

    [Theory]
    [InlineData("qwen2.5:7b", true, "Ready")]
    [InlineData("other-model:latest", false, "ModelNotPulled")]
    public async Task OllamaReadinessChecksInstalledModelTags(string installedModel, bool expectedReady, string expectedStatus)
    {
        var context = new AssistantTestContext();
        using var capacity = new ModelCapacity(Options.Create(context.Settings));
        using var http = CreateHttp((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/tags", request.RequestUri!.PathAndQuery);
            var payload = JsonSerializer.Serialize(new
            {
                models = new[]
                {
                    new { name = installedModel }
                }
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        });

        var client = new OllamaModelClient(http, capacity, Options.Create(CreateOllamaSettings()), Options.Create(context.Settings), NullLogger<OllamaModelClient>.Instance);
        var status = await client.GetStatusAsync(default);

        Assert.Equal(new ModelStatusDTO(expectedReady, expectedStatus), status);
    }

    [Fact]
    public async Task ChatServiceNaturalReplyUsesModelReplyAndVerifiedMenuCards()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Plan = new ChatPlanDTO
        {
            Intent = "greeting",
            Language = "vi",
            Preference = "none",
            Reply = "Chào bạn! Hôm nay quán có món Beef rice rất ngon, bạn có muốn thử không?",
            RecommendationKeys = ["m0", "hallucinated-key"],
            InformationKeys = []
        };

        var result = await context.Chat().Chat(context.Question("Xin chào"), default);

        Assert.Equal(1, context.ModelCalls);
        var card = Assert.Single(result.Items);
        var expectedName = context.ChatModelRequest!.Menu.Single(item => item.Key == "m0").Name;
        Assert.Equal(expectedName, card.ItemName);
        Assert.Contains(expectedName, result.Answer);
        Assert.DoesNotContain("m0", result.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hallucinated-key", result.Answer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChatServiceNaturalReplyStripsInternalMenuKeysFromAnswer()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Plan = new ChatPlanDTO
        {
            Intent = "recommendation",
            Language = "vi",
            Preference = "none",
            Reply = "Bạn có thể thử Beef rice (m0) và Lemon tea [m1] nhé!",
            RecommendationKeys = ["m0", "m1"],
            InformationKeys = []
        };

        var result = await context.Chat().Chat(context.Question("Gợi ý món giúp mình"), default);

        Assert.Equal(2, result.Items.Count);
        Assert.DoesNotContain("m0", result.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("m1", result.Answer, StringComparison.OrdinalIgnoreCase);
        foreach (var item in result.Items)
        {
            Assert.Contains(item.ItemName, result.Answer);
        }
    }

    [Fact]
    public async Task OllamaNaturalChatSendsMultiTurnHistoryAsNativeMessages()
    {
        var context = new AssistantTestContext();
        context.Settings.Provider = "Ollama";
        context.Settings.NaturalReply = true;
        using var capacity = new ModelCapacity(Options.Create(context.Settings));
        using var http = CreateHttp(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(body);
            var messages = json.RootElement.GetProperty("messages");
            Assert.Equal(4, messages.GetArrayLength());
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            Assert.Equal("user", messages[1].GetProperty("role").GetString());
            Assert.Equal("assistant", messages[2].GetProperty("role").GetString());
            Assert.Equal("user", messages[3].GetProperty("role").GetString());
            Assert.Equal(1.15, json.RootElement.GetProperty("options").GetProperty("repeat_penalty").GetDouble());
            return CreateOllamaChatResponse(new
            {
                reply = "Mình chỉ dựa vào mô tả thực đơn chứ chưa có số liệu bán chạy của quán đâu bạn nhé!",
                intent = "clarify",
                language = "vi",
                preference = "none",
                needsFoodVerification = false,
                rememberFoodRestriction = false,
                informationKeys = Array.Empty<string>(),
                recommendationKeys = Array.Empty<string>(),
                maximumPrice = (decimal?)null
            });
        });

        var client = new OllamaModelClient(http, capacity, Options.Create(CreateOllamaSettings()), Options.Create(context.Settings), NullLogger<OllamaModelClient>.Instance);
        var plan = await client.ChatAsync(new ChatModelRequestDTO(
            "dựa vào đâu?",
            [
                new ConversationTurn("user", "món nào best seller?"),
                new ConversationTurn("assistant", "Mình chưa có thống kê bán chạy của quán.")
            ],
            [new ModelItemDTO("m0", "Beef rice", "Main dishes", null, 45000, true)]), default);

        Assert.Contains("chưa có số liệu bán chạy", plan.Reply);
        Assert.Empty(plan.RecommendationKeys);
    }

    [Fact]
    public async Task ChatServiceNaturalReplyPrioritizesPopularItemsAndIncludesSmartContext()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Menu[0].PreparationTimeMinutes = 8;
        context.Menu[0].OptionSummary = "Size: Lớn (+10.000₫)";
        context.Plan = new ChatPlanDTO
        {
            Intent = "recommendation",
            Language = "vi",
            Preference = "none",
            Reply = "Theo thống kê đơn gần đây, Beef rice đang được gọi nhiều nhất với 42 phần và làm khá nhanh chỉ tầm 8 phút nhé!",
            RecommendationKeys = ["m0"],
            InformationKeys = []
        };

        var popularClient = new StubPopularMenuClient(new PopularMenuContextDTO(
            [new PopularMenuItemDTO(context.Menu[0].ItemId, 42, 30)],
            [new PopularMenuItemDTO(context.Menu[1].ItemId, 6, 4)],
            true,
            "Nguyễn Văn An"));
        var options = Options.Create(context.Settings);
        var chatService = new AI.BLL.Implements.ChatService(
            context,
            new AI.BLL.Implements.MenuContextReader(context, options),
            context,
            new ChatContextToken(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), TimeProvider.System),
            options,
            TimeProvider.System,
            popularClient);

        var result = await chatService.Chat(context.Question("Hôm nay nên gọi gì?"), default);

        Assert.NotNull(context.ChatModelRequest);
        Assert.NotEmpty(context.ChatModelRequest!.MealPeriod!);
        Assert.NotEmpty(context.ChatModelRequest.Categories);
        Assert.True(context.ChatModelRequest.IsCustomerLoggedIn);
        Assert.Equal("Nguyễn Văn An", context.ChatModelRequest.CustomerName);
        Assert.Contains(context.ChatModelRequest.TopOrderedSummary, line => line.Contains("Beef rice") && line.Contains("42"));
        Assert.Contains(context.ChatModelRequest.CustomerFavoriteSummary, line => line.Contains("Lemon tea") && line.Contains("6"));
        var topItem = context.ChatModelRequest.Menu.Single(item => item.Name == "Beef rice");
        Assert.Equal(42, topItem.OrderedQuantity);
        Assert.True(topItem.IsTopOrdered);
        Assert.Equal(8, topItem.PreparationTimeMinutes);
        Assert.Equal("Size: Lớn (+10.000₫)", topItem.OptionSummary);
        var favoriteItem = context.ChatModelRequest.Menu.Single(item => item.Name == "Lemon tea");
        Assert.Equal(6, favoriteItem.CustomerOrderedQuantity);
        Assert.True(favoriteItem.IsCustomerFavorite);
        Assert.Single(result.Items);
    }

    [Fact]
    public async Task OllamaNaturalChatPayloadIncludesCustomerFavoritesTopOrderedAndSmartMenuFields()
    {
        var context = new AssistantTestContext();
        context.Settings.Provider = "Ollama";
        context.Settings.NaturalReply = true;
        using var capacity = new ModelCapacity(Options.Create(context.Settings));
        using var http = CreateHttp(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(body);
            var userContent = json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            using var payload = JsonDocument.Parse(userContent);
            Assert.Equal("buổi trưa", payload.RootElement.GetProperty("mealPeriod").GetString());
            Assert.True(payload.RootElement.GetProperty("customer").GetProperty("isLoggedIn").GetBoolean());
            Assert.Equal("An", payload.RootElement.GetProperty("customer").GetProperty("name").GetString());
            Assert.Equal("Phở bò (khách đã đặt 5 phần)", payload.RootElement.GetProperty("customer").GetProperty("favoriteDishes")[0].GetString());
            Assert.Equal("Phở bò (đã gọi 25 phần)", payload.RootElement.GetProperty("topOrdered")[0].GetString());
            var row = payload.RootElement.GetProperty("menu")[0];
            Assert.Equal(7, row[5].GetInt32());
            Assert.Equal(25, row[6].GetInt32());
            Assert.True(row[7].GetBoolean());
            Assert.Equal(5, row[8].GetInt32());
            Assert.True(row[9].GetBoolean());
            Assert.Equal("Thêm trứng (+10.000₫)", row[10].GetString());
            return CreateOllamaChatResponse(new
            {
                reply = "Chào buổi trưa An! Mình thấy mấy lần trước bạn hay gọi Phở bò, hôm nay bạn muốn dùng lại món quen này không?",
                intent = "recommendation",
                language = "vi",
                preference = "warm",
                needsFoodVerification = false,
                rememberFoodRestriction = false,
                informationKeys = Array.Empty<string>(),
                recommendationKeys = new[] { "m0" },
                maximumPrice = (decimal?)null
            });
        });

        var client = new OllamaModelClient(http, capacity, Options.Create(CreateOllamaSettings()), Options.Create(context.Settings), NullLogger<OllamaModelClient>.Instance);
        var modelRequest = new ChatModelRequestDTO(
            "Gợi ý giúp mình món hôm nay",
            [],
            [
                new ModelItemDTO("m0", "Phở bò", "Món chính", "Nước dùng hầm xương", 65000, true)
                {
                    PreparationTimeMinutes = 7,
                    OrderedQuantity = 25,
                    IsTopOrdered = true,
                    CustomerOrderedQuantity = 5,
                    IsCustomerFavorite = true,
                    OptionSummary = "Thêm trứng (+10.000₫)"
                }
            ])
        {
            MealPeriod = "buổi trưa",
            IsCustomerLoggedIn = true,
            CustomerName = "An",
            CustomerFavoriteSummary = ["Phở bò (khách đã đặt 5 phần)"],
            TopOrderedSummary = ["Phở bò (đã gọi 25 phần)"],
            Categories = ["Món chính"]
        };

        var plan = await client.ChatAsync(modelRequest, default);

        Assert.Contains("Phở bò", plan.Reply);
    }

    [Fact]
    public async Task SmartCartRecommendationPrioritizesMissingMainAndDessertOverExtraDrinks()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Menu.Clear();
        var teaInCart = CreateDish("Trà đào cam sả thanh nhiệt", "Đồ uống", 35000);
        var nemInCart = CreateDish("Nem rán Hà Nội giòn rụm", "Khai vị", 55000);
        var goiInCart = CreateDish("Gỏi cuốn tôm thịt", "Khai vị", 45000);
        var coffee = CreateDish("Cà phê sữa đá Sài Gòn", "Đồ uống", 30000);
        var cola = CreateDish("Nước ngọt Coca Cola lon", "Đồ uống", 20000);
        var lotusTea = CreateDish("Trà sen vàng kem cheese", "Đồ uống", 45000);
        var pho = CreateDish("Phở bò tái lăn đặc biệt", "Món chính", 65000);
        var bunCha = CreateDish("Bún chả nướng than hoa", "Món chính", 60000);
        var che = CreateDish("Chè hạt sen long nhãn", "Tráng miệng", 35000);

        context.Menu.AddRange([teaInCart, nemInCart, goiInCart, coffee, cola, lotusTea, pho, bunCha, che]);
        context.Cart = context.Cart with
        {
            Items =
            [
                new CartLineDTO(teaInCart.ItemId, 1),
                new CartLineDTO(nemInCart.ItemId, 1),
                new CartLineDTO(goiInCart.ItemId, 1)
            ]
        };

        var popularClient = new StubPopularMenuClient(new PopularMenuContextDTO(
            [new PopularMenuItemDTO(pho.ItemId, 50, 35)],
            [],
            false,
            null));

        var options = Options.Create(context.Settings);
        var service = new AI.BLL.Implements.RecommendationService(
            context,
            context,
            new AI.BLL.Implements.MenuContextReader(context, options),
            context,
            options,
            TimeProvider.System,
            popularClient);

        context.ForcedSuggestions =
        [
            new ModelSuggestionDTO { Key = "m0", Reason = "Món chính bán chạy nhất quán để bữa ăn no tròn vị." },
            new ModelSuggestionDTO { Key = "m1", Reason = "Món chính đặc trưng Hà Nội rất hợp ăn kèm nem rán." },
            new ModelSuggestionDTO { Key = "m2", Reason = "Tráng miệng thanh mát cân bằng sau các món chiên rán." }
        ];

        var result = await service.Recommend(context.Request(3), default);

        Assert.NotNull(context.ModelRequest);
        Assert.Contains("Món chính", context.ModelRequest!.MissingCourses);
        Assert.Contains("Tráng miệng", context.ModelRequest.MissingCourses);
        Assert.DoesNotContain("Đồ uống", context.ModelRequest.MissingCourses);
        Assert.DoesNotContain(context.ModelRequest.Candidates, item => item.Category == "Đồ uống");
        Assert.Equal(3, result.Items.Count);
        Assert.All(result.Items, item => Assert.NotEqual("Đồ uống", item.Item.CategoryName));
        Assert.Contains(result.Items, item => item.Item.ItemId == pho.ItemId);
        Assert.Contains(result.Items, item => item.Item.ItemId == che.ItemId);
    }

    [Fact]
    public async Task SmartCartRecommendation_DrinkOnlyInCart_NeverSuggestsMoreDrinksEvenWhenNaturalReplyIsFalse()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = false;
        context.Menu.Clear();
        var lotusTea = CreateDish("Trà sen vàng kem cheese", "Đồ uống & Trà hoa quả", 40000);
        var peachTea = CreateDish("Trà đào cam sả thanh nhiệt", "Đồ uống & Trà hoa quả", 35000);
        var coffee = CreateDish("Cà phê sữa đá Sài Gòn", "Đồ uống & Trà hoa quả", 28000);
        var cola = CreateDish("Nước ngọt Coca Cola lon", "Đồ uống & Trà hoa quả", 18000);
        var pho = CreateDish("Phở bò tái lăn đặc biệt", "Món chính truyền thống", 65000);
        var bunCha = CreateDish("Bún chả nướng than hoa", "Món chính truyền thống", 60000);
        var goiCuon = CreateDish("Gỏi cuốn tôm thịt (3 cuốn)", "Khai vị đặc sắc", 45000);
        var che = CreateDish("Chè hạt sen long nhãn", "Tráng miệng thanh tao", 35000);

        context.Menu.AddRange([lotusTea, peachTea, coffee, cola, pho, bunCha, goiCuon, che]);
        context.Cart = context.Cart with
        {
            Items = [new CartLineDTO(lotusTea.ItemId, 1)]
        };

        var result = await context.Recommendations().Recommend(context.Request(3), default);

        Assert.NotNull(context.ModelRequest);
        Assert.DoesNotContain(context.ModelRequest!.Candidates, item => item.Category == "Đồ uống & Trà hoa quả");
        Assert.Equal(3, result.Items.Count);
        Assert.All(result.Items, item => Assert.NotEqual("Đồ uống & Trà hoa quả", item.Item.CategoryName));
        // Round-robin across missing courses gives 1 Main + 1 Starter + 1 Dessert.
        Assert.Contains(result.Items, item => item.Item.CategoryName == "Món chính truyền thống");
        Assert.Contains(result.Items, item => item.Item.CategoryName == "Khai vị đặc sắc");
        Assert.Contains(result.Items, item => item.Item.CategoryName == "Tráng miệng thanh tao");
    }

    [Fact]
    public async Task SmartCartRecommendation_OnlyTwoDessertsMissing_StillExcludesExtraDrinks()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Menu.Clear();
        var pho = CreateDish("Phở bò tái lăn đặc biệt", "Món chính truyền thống", 65000);
        var bunCha = CreateDish("Bún chả nướng than hoa", "Món chính truyền thống", 60000);
        var nem = CreateDish("Nem rán Hà Nội giòn rụm", "Khai vị đặc sắc", 55000);
        var goiCuon = CreateDish("Gỏi cuốn tôm thịt (3 cuốn)", "Khai vị đặc sắc", 45000);
        var peachTea = CreateDish("Trà đào cam sả thanh nhiệt", "Đồ uống & Trà hoa quả", 35000);
        var coffee = CreateDish("Cà phê sữa đá Sài Gòn", "Đồ uống & Trà hoa quả", 28000);
        var cola = CreateDish("Nước ngọt Coca Cola lon", "Đồ uống & Trà hoa quả", 18000);
        var che = CreateDish("Chè hạt sen long nhãn", "Tráng miệng thanh tao", 35000);
        var kem = CreateDish("Kem dừa Côn Đảo", "Tráng miệng thanh tao", 35000);

        context.Menu.AddRange([pho, bunCha, nem, goiCuon, peachTea, coffee, cola, che, kem]);
        context.Cart = context.Cart with
        {
            Items =
            [
                new CartLineDTO(pho.ItemId, 1),
                new CartLineDTO(nem.ItemId, 1),
                new CartLineDTO(peachTea.ItemId, 1)
            ]
        };

        var result = await context.Recommendations().Recommend(context.Request(3), default);

        Assert.NotNull(context.ModelRequest);
        Assert.DoesNotContain(context.ModelRequest!.Candidates, item => item.Category == "Đồ uống & Trà hoa quả");
        Assert.Contains(result.Items, item => item.Item.ItemId == che.ItemId);
        Assert.Contains(result.Items, item => item.Item.ItemId == kem.ItemId);
    }

    [Fact]
    public async Task OllamaNaturalRecommendUsesNaturalReasonAndMissingCoursesPayload()
    {
        var context = new AssistantTestContext();
        context.Settings.Provider = "Ollama";
        context.Settings.NaturalReply = true;
        using var capacity = new ModelCapacity(Options.Create(context.Settings));
        using var http = CreateHttp(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(body);
            var userContent = json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            using var payload = JsonDocument.Parse(userContent);
            Assert.Equal("Món chính", payload.RootElement.GetProperty("missingCourses")[0].GetString());
            Assert.Equal("Phở bò (50 phần)", payload.RootElement.GetProperty("topOrdered")[0].GetString());
            return CreateOllamaChatResponse(new
            {
                suggestions = new[]
                {
                    new { key = "m0", reason = "Món chính bán chạy nhất giúp bữa ăn trọn vị hơn." }
                }
            });
        });

        var client = new OllamaModelClient(http, capacity, Options.Create(CreateOllamaSettings()), Options.Create(context.Settings), NullLogger<OllamaModelClient>.Instance);
        var req = new RecommendationModelRequestDTO(
            [new ModelCartLineDTO("Trà đào", "Đồ uống", 1)],
            [new ModelItemDTO("m0", "Phở bò", "Món chính", "Nước dùng đậm đà", 65000, true) { OrderedQuantity = 50, IsTopOrdered = true }],
            1)
        {
            PresentCourses = ["Đồ uống"],
            MissingCourses = ["Món chính"],
            TopOrdered = ["Phở bò (50 phần)"]
        };

        var result = await client.RecommendAsync(req, default);

        var suggestion = Assert.Single(result);
        Assert.Equal("m0", suggestion.Key);
        Assert.Equal("Món chính bán chạy nhất giúp bữa ăn trọn vị hơn.", suggestion.Reason);
    }

    [Fact]
    public async Task ChatServiceNaturalReply_MonKhac_ExcludesPreviouslyPresentedDishesWithAndWithoutContext()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Menu.Clear();
        var tea = CreateDish("Trà đào cam sả thanh nhiệt", "Đồ uống", 35000);
        var goiCuon = CreateDish("Gỏi cuốn tôm thịt (3 cuốn)", "Khai vị", 45000);
        var pho = CreateDish("Phở bò tái lăn đặc biệt", "Món chính", 65000);
        var bunCha = CreateDish("Bún chả nướng than hoa", "Món chính", 60000);
        var nem = CreateDish("Nem rán Hà Nội giòn rụm", "Khai vị", 55000);
        var che = CreateDish("Chè hạt sen long nhãn", "Tráng miệng", 35000);
        context.Menu.AddRange([tea, goiCuon, pho, bunCha, nem, che]);

        var popularClient = new StubPopularMenuClient(new PopularMenuContextDTO(
            [new PopularMenuItemDTO(tea.ItemId, 80, 50), new PopularMenuItemDTO(goiCuon.ItemId, 75, 45), new PopularMenuItemDTO(pho.ItemId, 40, 20)],
            [new PopularMenuItemDTO(tea.ItemId, 10, 8), new PopularMenuItemDTO(goiCuon.ItemId, 9, 7)],
            true,
            "Nguyễn Văn An"));
        var options = Options.Create(context.Settings);
        var chatService = new AI.BLL.Implements.ChatService(
            context,
            new AI.BLL.Implements.MenuContextReader(context, options),
            context,
            new ChatContextToken(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), TimeProvider.System),
            options,
            TimeProvider.System,
            popularClient);

        context.Plan = new ChatPlanDTO
        {
            Intent = "recommendation",
            Language = "vi",
            Preference = "cool",
            Reply = "Bạn có thể thử Trà đào cam sả thanh nhiệt hoặc Gỏi cuốn tôm thịt (3 cuốn) nhé!",
            RecommendationKeys = ["m0", "m1"],
            InformationKeys = []
        };
        var turn1 = await chatService.Chat(context.Question("gợi ý món"), default);
        Assert.Contains(turn1.Items, item => item.ItemId == tea.ItemId);
        Assert.Contains(turn1.Items, item => item.ItemId == goiCuon.ItemId);

        // Model stubbornly repeats excluded dish names and returns empty keys; backend must still return fresh dishes in Vietnamese.
        context.Plan = new ChatPlanDTO
        {
            Intent = "recommendation",
            Language = "vi",
            Preference = "none",
            Reply = "Chào bạn, tôi khuyên bạn thử Trà đào cam sả thanh nhiệt hoặc Gỏi cuốn tôm thịt (3 cuốn).",
            RecommendationKeys = [],
            InformationKeys = []
        };
        var turn2WithContext = await chatService.Chat(context.Question("món khác") with
        {
            ConversationContext = turn1.ConversationContext,
            History =
            [
                new ConversationTurn("user", "gợi ý món"),
                new ConversationTurn("assistant", turn1.Answer)
            ]
        }, default);

        Assert.NotNull(context.ChatModelRequest);
        Assert.True(context.ChatModelRequest!.WantsAlternativeDishes);
        Assert.Contains(tea.ItemName, context.ChatModelRequest.ExcludedDishNames);
        Assert.Contains(goiCuon.ItemName, context.ChatModelRequest.ExcludedDishNames);
        Assert.DoesNotContain(context.ChatModelRequest.Menu, item => item.Name == tea.ItemName);
        Assert.DoesNotContain(context.ChatModelRequest.Menu, item => item.Name == goiCuon.ItemName);
        Assert.DoesNotContain(context.ChatModelRequest.TopOrderedSummary, line => line.Contains(tea.ItemName));
        Assert.DoesNotContain(context.ChatModelRequest.CustomerFavoriteSummary, line => line.Contains(goiCuon.ItemName));
        Assert.NotEmpty(turn2WithContext.Items);
        Assert.DoesNotContain(turn2WithContext.Items, item => item.ItemId == tea.ItemId);
        Assert.DoesNotContain(turn2WithContext.Items, item => item.ItemId == goiCuon.ItemId);
        Assert.True(VietnameseTextGuard.IsVietnameseText(turn2WithContext.Answer));
        Assert.DoesNotContain("Trà đào cam sả", turn2WithContext.Answer);
        Assert.DoesNotContain("Gỏi cuốn tôm thịt", turn2WithContext.Answer);

        // Even when FE omits ConversationContext and only sends natural prose History (without "(3 cuốn)"), excluded dishes must NOT repeat.
        var turn2WithoutContext = await chatService.Chat(context.Question("món khác") with
        {
            ConversationContext = null,
            History =
            [
                new ConversationTurn("user", "gợi ý món"),
                new ConversationTurn("assistant", "Bạn có thể thử Trà đào cam sả thanh nhiệt và Gỏi cuốn tôm thịt rất ngon.")
            ]
        }, default);

        Assert.NotEmpty(turn2WithoutContext.Items);
        Assert.DoesNotContain(turn2WithoutContext.Items, item => item.ItemId == tea.ItemId);
        Assert.DoesNotContain(turn2WithoutContext.Items, item => item.ItemId == goiCuon.ItemId);
        Assert.DoesNotContain(context.ChatModelRequest!.Menu, item => item.Name == tea.ItemName);
        Assert.DoesNotContain(context.ChatModelRequest.Menu, item => item.Name == goiCuon.ItemName);
    }

    [Fact]
    public async Task ChatServiceNaturalReply_MonKhac_CyclesAndResetsWhenAllMenuDishesSuggested()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Menu.Clear();
        var dish1 = CreateDish("Phở bò tái lăn", "Món chính", 65000);
        var dish2 = CreateDish("Bún chả nướng", "Món chính", 60000);
        var dish3 = CreateDish("Trà đào cam sả", "Đồ uống", 35000);
        var dish4 = CreateDish("Chè hạt sen", "Tráng miệng", 35000);
        context.Menu.AddRange([dish1, dish2, dish3, dish4]);

        var chatService = context.Chat();
        context.Plan = new ChatPlanDTO
        {
            Intent = "recommendation",
            Language = "vi",
            Reply = "Mình gợi ý Phở bò tái lăn và Bún chả nướng cho bạn nhé!",
            RecommendationKeys = ["m0", "m1"],
            InformationKeys = []
        };
        var turn1 = await chatService.Chat(context.Question("gợi ý món"), default);
        Assert.Equal(2, turn1.Items.Count);

        context.Plan = new ChatPlanDTO
        {
            Intent = "recommendation",
            Language = "vi",
            Reply = "Bạn có thể đổi sang Trà đào cam sả và Chè hạt sen nhé!",
            RecommendationKeys = ["m0", "m1"],
            InformationKeys = []
        };
        var turn2 = await chatService.Chat(context.Question("món khác") with
        {
            ConversationContext = turn1.ConversationContext
        }, default);
        Assert.Equal(2, turn2.Items.Count);
        Assert.DoesNotContain(turn2.Items, item => turn1.Items.Any(prior => prior.ItemId == item.ItemId));

        var turn3 = await chatService.Chat(context.Question("món khác") with
        {
            ConversationContext = turn2.ConversationContext
        }, default);
        Assert.Empty(turn3.Items);
        Assert.Contains("gợi ý hết", turn3.Answer);
        Assert.True(VietnameseTextGuard.IsVietnameseText(turn3.Answer));
    }

    [Theory]
    [InlineData("Experience our delicious menu! I recommend trying Beef rice today.")]
    [InlineData("为您推荐今天的特色菜品，非常美味！")]
    public async Task ChatServiceNaturalReply_NonVietnameseModelReply_FallsBackToVietnamese(string nonVietnameseReply)
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Plan = new ChatPlanDTO
        {
            Intent = "recommendation",
            Language = "en",
            Preference = "none",
            Reply = nonVietnameseReply,
            RecommendationKeys = ["m0"],
            InformationKeys = []
        };

        var result = await context.Chat().Chat(context.Question("Gợi ý món ngon giúp mình"), default);

        Assert.True(VietnameseTextGuard.IsVietnameseText(result.Answer));
        Assert.DoesNotContain("Experience", result.Answer);
        Assert.DoesNotContain("推荐", result.Answer);
        Assert.Single(result.Items);
    }

    [Fact]
    public async Task SmartCartRecommendation_EnglishReasonFromModel_FallsBackToVietnamese()
    {
        var context = new AssistantTestContext();
        context.Settings.NaturalReply = true;
        context.Menu.Clear();
        var teaInCart = CreateDish("Trà đào cam sả thanh nhiệt", "Đồ uống", 35000);
        var pho = CreateDish("Phở bò tái lăn đặc biệt", "Món chính", 65000);
        context.Menu.AddRange([teaInCart, pho]);
        context.Cart = context.Cart with
        {
            Items = [new CartLineDTO(teaInCart.ItemId, 1)]
        };
        context.ForcedSuggestions =
        [
            new ModelSuggestionDTO
            {
                Key = "m0",
                Reason = "Pairs well with your refreshing drink choice for a balanced meal."
            }
        ];

        var options = Options.Create(context.Settings);
        var service = new AI.BLL.Implements.RecommendationService(
            context,
            context,
            new AI.BLL.Implements.MenuContextReader(context, options),
            context,
            options,
            TimeProvider.System,
            new StubPopularMenuClient(new PopularMenuContextDTO([new PopularMenuItemDTO(pho.ItemId, 30, 15)], [], false, null)));

        var result = await service.Recommend(context.Request(1), default);

        var item = Assert.Single(result.Items);
        Assert.True(VietnameseTextGuard.IsVietnameseText(item.Reason));
        Assert.DoesNotContain("Pairs well", item.Reason);
    }

    [Fact]
    public async Task OllamaDishDescription_RetriesEnglishOutputAndReturnsVietnameseOnly()
    {
        var context = new AssistantTestContext();
        context.Settings.Provider = "Ollama";
        context.Settings.NaturalReply = true;
        using var capacity = new ModelCapacity(Options.Create(context.Settings));
        var calls = 0;
        using var http = CreateHttp(async (request, ct) =>
        {
            calls++;
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(body);
            var systemPrompt = json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
            Assert.Contains("tiếng Việt", systemPrompt);

            if (calls == 1)
            {
                return CreateOllamaChatResponse(new
                {
                    description = "Experience the bold richness of traditional Vietnamese coffee balanced with fresh pasteurized milk. Served over ice for a refreshing, authentic Saigon-style caffeine kick.",
                    shortTag = "Classic Saigon Coffee"
                });
            }

            return CreateOllamaChatResponse(new
            {
                description = "Cà phê sữa đá Sài Gòn đậm vị cà phê rang xay hòa quyện cùng sữa đặc béo ngọt. Dùng với đá viên mát lạnh, mang lại hương vị quen thuộc và sảng khoái.",
                shortTag = "Đậm đà chuẩn vị"
            });
        });

        var client = new OllamaModelClient(http, capacity, Options.Create(CreateOllamaSettings()), Options.Create(context.Settings), NullLogger<OllamaModelClient>.Instance);
        var result = await client.GenerateDishDescriptionAsync(
            new DishDescriptionRequestDTO("Cà phê sữa đá Sài Gòn", "Đồ uống & Trà hoa quả", ["Cà phê rang xay", "Sữa đặc"]),
            default);

        Assert.Equal(2, calls);
        Assert.NotNull(result);
        Assert.True(VietnameseTextGuard.IsVietnameseText(result!.Value.Description));
        Assert.Equal("Đậm đà chuẩn vị", result.Value.ShortTag);
    }

    [Fact]
    public async Task OllamaNaturalChatPayload_IncludesAlternativeFlagExcludedNamesAndVietnameseSystemPrompt()
    {
        var context = new AssistantTestContext();
        context.Settings.Provider = "Ollama";
        context.Settings.NaturalReply = true;
        using var capacity = new ModelCapacity(Options.Create(context.Settings));
        using var http = CreateHttp(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(body);
            var systemPrompt = json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
            Assert.Contains("tiếng Việt", systemPrompt);
            Assert.Contains("excludedDishNames", systemPrompt);

            var userContent = json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            using var payload = JsonDocument.Parse(userContent);
            var ctx = payload.RootElement.GetProperty("context");
            Assert.True(ctx.GetProperty("wantsAlternativeDishes").GetBoolean());
            Assert.Equal("Trà đào cam sả thanh nhiệt", ctx.GetProperty("excludedDishNames")[0].GetString());
            return CreateOllamaChatResponse(new
            {
                reply = "Bạn có thể đổi sang Phở bò tái lăn đặc biệt nhé!",
                intent = "recommendation",
                language = "vi",
                preference = "none",
                needsFoodVerification = false,
                rememberFoodRestriction = false,
                informationKeys = Array.Empty<string>(),
                recommendationKeys = new[] { "m0" },
                maximumPrice = (decimal?)null
            });
        });

        var client = new OllamaModelClient(http, capacity, Options.Create(CreateOllamaSettings()), Options.Create(context.Settings), NullLogger<OllamaModelClient>.Instance);
        var req = new ChatModelRequestDTO(
            "món khác",
            [],
            [new ModelItemDTO("m0", "Phở bò tái lăn đặc biệt", "Món chính", "Nước dùng đậm đà", 65000, true)])
        {
            WantsAlternativeDishes = true,
            ExcludedDishNames = ["Trà đào cam sả thanh nhiệt"]
        };

        var plan = await client.ChatAsync(req, default);
        Assert.Contains("Phở bò tái lăn đặc biệt", plan.Reply);
    }

    private static MenuItemDTO CreateDish(string name, string category, decimal price)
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

    private sealed class StubPopularMenuClient(PopularMenuContextDTO insights) : IPopularMenuClient
    {
        public Task<PopularMenuContextDTO> GetMenuInsightsAsync(GuestContext guest, VerifiedGuest verifiedGuest, int limit, int days, CancellationToken ct)
        {
            return Task.FromResult(insights);
        }
    }

    private static OllamaSettings CreateOllamaSettings()
    {
        return new OllamaSettings
        {
            Endpoint = "http://ollama:11434",
            Model = "qwen2.5:7b",
            MaximumOutputTokens = 512,
            MaximumPromptCharacters = 12000,
            ReadinessTimeoutSeconds = 5,
            RequestTimeoutSeconds = 45,
            Temperature = 0.5,
            KeepAlive = "30m"
        };
    }

    private static HttpClient CreateHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    {
        return new HttpClient(new StubHandler(send))
        {
            BaseAddress = new Uri("http://ollama:11434/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static HttpResponseMessage CreateOllamaChatResponse(object content)
    {
        var body = JsonSerializer.Serialize(new
        {
            message = new
            {
                role = "assistant",
                content = JsonSerializer.Serialize(content)
            },
            prompt_eval_count = 120,
            eval_count = 45
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return send(request, ct);
        }
    }
}
