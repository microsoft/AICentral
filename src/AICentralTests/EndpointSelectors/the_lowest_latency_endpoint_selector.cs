using System.Net;
using System.Text;
using AICentralOpenAIMock;
using AICentralTests.TestHelpers;
using AICentralWeb;
using Newtonsoft.Json;
using OpenAIMock;
using Shouldly;
using Xunit.Abstractions;

namespace AICentralTests.EndpointSelectors;

public class the_lowest_latency_endpoint_selector : IClassFixture<TestWebApplicationFactory<Program>>, IDisposable
{
    private readonly TestWebApplicationFactory<Program> _factory;
    private readonly HttpClient _httpClient;

    public the_lowest_latency_endpoint_selector(TestWebApplicationFactory<Program> factory, ITestOutputHelper testOutputHelper)
    {
        _factory = factory;
        _factory.OutputHelper = testOutputHelper;
        _httpClient = factory.CreateClient();
    }

    [Fact]
    public async Task finds_the_lowest_latency_endpoint()
    {
        var rnd = new Random(Environment.TickCount);
        _factory.Services.SeedChatCompletions(TestPipelines.FastEndpoint, "random", async () =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(rnd.Next(0, 5)));
                return OpenAIFakeResponses.FakeChatCompletionsResponse();
            });
        _factory.Services.SeedChatCompletions(TestPipelines.SlowEndpoint, "random", async () =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(rnd.Next(25, 60)));
                return OpenAIFakeResponses.FakeChatCompletionsResponse();
            });

        var results = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            await Task.Delay(rnd.Next(0, 25));
            return await _httpClient.PostAsync(
                $"http://lowest-latency-tester.localtest.me/openai/deployments/random/chat/completions?api-version={OpenAITestEx.OpenAIClientApiVersion}",
                new StringContent(JsonConvert.SerializeObject(new
                {
                    messages = new[]
                    {
                        new { role = "system", content = "You are a helpful assistant." },
                    },
                    max_tokens = 5
                }), Encoding.UTF8, "application/json"));
        }));

        var slowEndpointCount = results.Count(x => x.Headers.GetValues("x-aicentral-server").Single().EndsWith(TestPipelines.SlowEndpoint));
        var fastEndpointCount = results.Count(x => x.Headers.GetValues("x-aicentral-server").Single().EndsWith(TestPipelines.FastEndpoint));

        fastEndpointCount.ShouldBeInRange(70, 100);
        slowEndpointCount.ShouldBeInRange(0, 30);
    }

    [Fact]
    public async Task falls_back_when_nested_inside_priority_endpoint_selector_and_all_primary_endpoints_fail()
    {
        _factory.Services.SeedChatCompletions(TestPipelines.Endpoint500, "Model1",
            () => Task.FromResult(OpenAIFakeResponses.InternalServerErrorResponse()));
        _factory.Services.SeedChatCompletions(TestPipelines.Endpoint404, "Model1",
            () => Task.FromResult(OpenAIFakeResponses.NotFoundResponse()));
        _factory.Services.SeedChatCompletions(TestPipelines.Endpoint200, "Model1",
            () => Task.FromResult(OpenAIFakeResponses.FakeChatCompletionsResponse()));

        var result = await _httpClient.PostAsync(
            $"http://azure-noauth-priority-lowest-latency.localtest.me/openai/deployments/Model1/chat/completions?api-version={OpenAITestEx.OpenAIClientApiVersion}",
            new StringContent(JsonConvert.SerializeObject(new
            {
                messages = new[]
                {
                    new { role = "system", content = "You are a helpful assistant." },
                },
                max_tokens = 5
            }), Encoding.UTF8, "application/json"));

        result.StatusCode.ShouldBe(HttpStatusCode.OK);
        result.Headers.GetValues("x-aicentral-failed-servers").ShouldContain(TestPipelines.Endpoint500);
        result.Headers.GetValues("x-aicentral-failed-servers").ShouldContain(TestPipelines.Endpoint404);
        result.Headers.GetValues("x-aicentral-server").Single().ShouldBe(TestPipelines.Endpoint200);
    }

    [Fact]
    public async Task returns_bad_gateway_when_all_endpoints_throw_http_request_exception()
    {
        _factory.Services.SeedChatCompletions(TestPipelines.FastEndpoint, "random",
            () => Task.FromException<HttpResponseMessage>(new HttpRequestException("Simulated transport failure")));
        _factory.Services.SeedChatCompletions(TestPipelines.SlowEndpoint, "random",
            () => Task.FromException<HttpResponseMessage>(new HttpRequestException("Simulated transport failure")));

        var result = await _httpClient.PostAsync(
            $"http://lowest-latency-tester.localtest.me/openai/deployments/random/chat/completions?api-version={OpenAITestEx.OpenAIClientApiVersion}",
            new StringContent(JsonConvert.SerializeObject(new
            {
                messages = new[]
                {
                    new { role = "system", content = "You are a helpful assistant." },
                },
                max_tokens = 5
            }), Encoding.UTF8, "application/json"));

        result.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
    }

    public void Dispose()
    {
        _factory.Services.ClearSeededMessages();
    }
}