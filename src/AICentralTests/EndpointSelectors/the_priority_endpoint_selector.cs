using System.Net;
using AICentral.Core;
using AICentral.EndpointSelectors.Priority;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace AICentralTests.EndpointSelectors;

public class the_priority_endpoint_selector
{
    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task tries_another_fallback_after_a_retryable_response(HttpStatusCode statusCode)
    {
        var calls = new List<bool>();
        var expected = new AICentralResponse(null!, null!);
        var primary = new TestDispatcher(_ => throw new HttpRequestException("primary failed"));
        var fallback = new TestDispatcher(isLastChance =>
        {
            calls.Add(isLastChance);
            if (calls.Count == 1)
            {
                using var response = new HttpResponseMessage(statusCode);
                if (!isLastChance) response.EnsureSuccessStatusCode();
            }

            return expected;
        });
        var selector = new PriorityEndpointSelector(new[] { primary }, new[] { fallback, fallback });

        var result = await selector.Handle(CreateContext(), null!, true, null!, CancellationToken.None);

        result.ShouldBeSameAs(expected);
        calls.ShouldBe(new[] { false, true });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task only_the_final_fallback_can_be_the_last_chance(bool isLastChance)
    {
        var calls = new List<bool>();
        var expected = new AICentralResponse(null!, null!);
        var primary = new TestDispatcher(lastChance =>
        {
            lastChance.ShouldBeFalse();
            throw new HttpRequestException("primary failed");
        });
        var fallback = new TestDispatcher(lastChance =>
        {
            calls.Add(lastChance);
            if (!lastChance) throw new HttpRequestException("fallback failed");
            return expected;
        });
        var selector = new PriorityEndpointSelector(new[] { primary }, new[] { fallback, fallback });

        if (isLastChance)
        {
            var result = await selector.Handle(CreateContext(), null!, true, null!, CancellationToken.None);
            result.ShouldBeSameAs(expected);
        }
        else
        {
            await Should.ThrowAsync<HttpRequestException>(() =>
                selector.Handle(CreateContext(), null!, false, null!, CancellationToken.None));
        }

        calls.ShouldBe(new[] { false, isLastChance });
    }

    [Fact]
    public async Task rethrows_the_primary_failure_when_there_are_no_fallbacks()
    {
        var failure = new HttpRequestException("primary failed");
        var primary = new TestDispatcher(_ => throw failure);
        var selector = new PriorityEndpointSelector(new[] { primary }, Array.Empty<IEndpointDispatcher>());

        var result = await Should.ThrowAsync<HttpRequestException>(() =>
            selector.Handle(CreateContext(), null!, true, null!, CancellationToken.None));

        result.ShouldBeSameAs(failure);
    }

    private static IRequestContext CreateContext()
    {
        var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        return new HttpContextWrapper(new DefaultHttpContext { RequestServices = services });
    }

    private sealed class TestDispatcher(Func<bool, AICentralResponse> handle) : IEndpointDispatcher
    {
        public Task<AICentralResponse> Handle(
            IRequestContext context,
            IncomingCallDetails callInformation,
            bool isLastChance,
            IResponseGenerator responseGenerator,
            CancellationToken cancellationToken) => Task.FromResult(handle(isLastChance));

        public bool IsAffinityRequestToMe(string affinityHeaderValue) => false;
    }
}
