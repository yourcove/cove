using System.Net;
using System.Text;
using Cove.Api.Services;
using Cove.Core.Common;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

public class MetadataServerRetryTests
{
    private const string Ok = """{ "data": { "me": { "name": "tester" } } }""";
    private const string TimedOut = """{ "errors": [{ "message": "maximum request handling time exceeded" }] }""";

    [Fact]
    public async Task AServerErrorThatPasses_IsAskedAgainAndSucceeds()
    {
        var run = await ValidateAsync(Json(TimedOut), Json(Ok));

        Assert.True(run.Result.Valid);
        Assert.Equal(2, run.Requests);
        Assert.Equal([TimeSpan.FromSeconds(1)], run.Waits);
    }

    [Fact]
    public async Task AServerErrorThatStays_IsAskedOnceMoreThenReported()
    {
        var run = await ValidateAsync(Json(TimedOut), Json(TimedOut), Json(Ok));

        Assert.False(run.Result.Valid);
        Assert.Equal(2, run.Requests);
    }

    [Fact]
    public async Task AnUnavailableServer_IsAskedTwiceMoreThenReported()
    {
        var run = await ValidateAsync(
            Status(HttpStatusCode.ServiceUnavailable), Status(HttpStatusCode.BadGateway), Status(HttpStatusCode.ServiceUnavailable), Json(Ok));

        Assert.False(run.Result.Valid);
        Assert.Equal(3, run.Requests);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)], run.Waits);
    }

    [Fact]
    public async Task ARateLimitedRequest_WaitsAsLongAsTheServerAsked()
    {
        var limited = Status(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));

        var run = await ValidateAsync(limited, Json(Ok));

        Assert.True(run.Result.Valid);
        Assert.Equal([TimeSpan.FromSeconds(7)], run.Waits);
    }

    [Fact]
    public async Task ARateLimitPageInHtml_IsRetriedLikeAnyOtherBusyAnswer()
    {
        var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent("<!DOCTYPE html><html><title>Error 1015</title></html>", Encoding.UTF8, "text/html"),
        };

        var run = await ValidateAsync(limited, Json(Ok));

        Assert.True(run.Result.Valid);
        Assert.Equal(2, run.Requests);
    }

    [Fact]
    public async Task AServerThatAsksForALongWait_IsReportedInstead()
    {
        var limited = Status(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(10));

        var run = await ValidateAsync(limited, Json(Ok));

        Assert.False(run.Result.Valid);
        Assert.Equal(1, run.Requests);
        Assert.Empty(run.Waits);
    }

    [Theory]
    [InlineData("""{ "errors": [{ "message": "Not authorized" }] }""")]
    [InlineData("""{ "errors": [{ "message": "Cannot query field \"nope\" on type \"Query\"." }] }""")]
    public async Task AnErrorTheRequestCaused_IsNotAskedAgain(string body)
    {
        var run = await ValidateAsync(Json(body), Json(Ok));

        Assert.False(run.Result.Valid);
        Assert.Equal(1, run.Requests);
    }

    [Fact]
    public async Task ARefusedRequest_IsNotAskedAgain()
    {
        var run = await ValidateAsync(Status(HttpStatusCode.Forbidden), Json(Ok));

        Assert.False(run.Result.Valid);
        Assert.Equal(1, run.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WithoutAConfiguredUserAgent_RequestsNameCove(string configured)
    {
        var run = await ValidateAsync(configured, Json(Ok));

        Assert.Equal([$"Cove/{CoveVersion.Numeric} (+https://github.com/yourcove/cove)"], run.UserAgents);
    }

    [Fact]
    public async Task AConfiguredUserAgent_IsSentOnEveryTry()
    {
        const string browser = "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0";

        var run = await ValidateAsync($" {browser} ", Status(HttpStatusCode.ServiceUnavailable), Json(Ok));

        Assert.Equal([browser, browser], run.UserAgents);
    }

    [Fact]
    public async Task AFirewallsBlockPage_IsReportedAsBlockedRatherThanAsAnInvalidEndpoint()
    {
        var blocked = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("<!DOCTYPE html><html><title>Sorry, you have been blocked</title></html>", Encoding.UTF8, "text/html"),
        };

        var run = await ValidateAsync(blocked, Json(Ok));

        Assert.False(run.Result.Valid);
        Assert.Equal(1, run.Requests);
        Assert.StartsWith("Request blocked: https://retry.example/graphql", run.Result.Status);
        Assert.Contains("HTTP 403", run.Result.Status);
        Assert.Contains("User agent", run.Result.Status);
    }

    private sealed record Run(MetadataServerValidationResultDto Result, int Requests, List<TimeSpan> Waits, List<string> UserAgents);

    private static Task<Run> ValidateAsync(params HttpResponseMessage[] responses)
        => ValidateAsync(string.Empty, responses);

    private static async Task<Run> ValidateAsync(string userAgent, params HttpResponseMessage[] responses)
    {
        var handler = new QueueHandler(responses);
        var waits = new List<TimeSpan>();
        var service = new MetadataServerService(
            new HttpClient(handler), new CoveConfiguration(), null!, null!, null!, null!, NullLogger<MetadataServerService>.Instance)
        {
            RetryDelay = (wait, _) =>
            {
                waits.Add(wait);
                return Task.CompletedTask;
            },
        };

        var result = await service.ValidateAsync(
            new MetadataServerDto { Endpoint = "https://retry.example/graphql", ApiKey = "key", Name = "Retry Box", UserAgent = userAgent },
            TestContext.Current.CancellationToken);
        return new Run(result, handler.Requests, waits, handler.UserAgents);
    }

    private static HttpResponseMessage Json(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Status(HttpStatusCode status)
        => new(status) { Content = new StringContent(string.Empty) };

    private sealed class QueueHandler(HttpResponseMessage[] responses) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        public List<string> UserAgents { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            UserAgents.Add(request.Headers.UserAgent.ToString());
            return Task.FromResult(responses[Requests++]);
        }
    }
}
