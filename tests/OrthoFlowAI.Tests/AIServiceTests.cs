using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Infrastructure.Services;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Tests;

public class AIServiceTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            const string json = """{"choices":[{"message":{"content":"answer"}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static (AIService Service, CapturingHandler Handler) Create(string apiKey = "test-key", string baseUrl = "https://api.openai.com/v1")
    {
        var handler = new CapturingHandler();
        var settings = Options.Create(new OpenAISettings { ApiKey = apiKey, BaseUrl = baseUrl, Model = "test-model" });
        return (new AIService(new HttpClient(handler), settings, NullLogger<AIService>.Instance), handler);
    }

    [Theory]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("https://api.openai.com/v1/")]
    public async Task Calls_go_to_the_v1_chat_completions_address(string baseUrl)
    {
        var (service, handler) = Create(baseUrl: baseUrl);

        var result = await service.ClinicalChatAsync("What causes white spots after braces?");

        Assert.True(result.Success);
        Assert.Equal("https://api.openai.com/v1/chat/completions", handler.Request!.RequestUri!.ToString());
    }

    [Fact]
    public async Task Without_an_api_key_nothing_is_sent_and_the_reason_is_clear()
    {
        var (service, handler) = Create(apiKey: "");

        var result = await service.ClinicalChatAsync("Question");

        Assert.False(result.Success);
        Assert.Equal(AIService.NotConfiguredMessage, result.Message);
        Assert.Null(handler.Request);
    }

    [Fact]
    public async Task Arabic_pages_ask_for_an_arabic_answer()
    {
        var (service, handler) = Create();

        await service.ClinicalChatAsync("Question", "ar");

        Assert.Contains("in Arabic", handler.Body);
    }
}
