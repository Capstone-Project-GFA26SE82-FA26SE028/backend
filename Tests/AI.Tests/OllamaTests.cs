using System.Net;
using System.Text;
using System.Text.Json;
using AI.API.Clients;
using AI.API.Extensions;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Settings;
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
        Assert.Equal("Chào bạn! Hôm nay quán có món Beef rice rất ngon, bạn có muốn thử không?", result.Answer);
        var card = Assert.Single(result.Items);
        Assert.Equal(context.Menu[0].ItemId, card.ItemId);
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
