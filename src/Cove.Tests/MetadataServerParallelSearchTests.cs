using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Cove.Api.Services;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

public class MetadataServerParallelSearchTests
{
    [Fact]
    public async Task Research_AsksEveryServerAtTheSameTime()
    {
        // No request is answered until both servers have been asked, so asking them one after
        // the other would leave the first waiting until it gives up.
        var handler = new WaitsForBothServersHandler();
        var service = new MetadataServerService(
            new HttpClient(handler),
            new CoveConfiguration
            {
                Scraping = new ScrapingConfig
                {
                    MetadataServers =
                    [
                        new MetadataServerInstance { Endpoint = "https://one.example/graphql", ApiKey = "key", Name = "One" },
                        new MetadataServerInstance { Endpoint = "https://two.example/graphql", ApiKey = "key", Name = "Two" },
                    ],
                },
            },
            null!, null!, null!, null!, NullLogger<MetadataServerService>.Instance);

        var video = new Video { Title = "Local Video" };
        var file = new VideoFile { Basename = "local-video.mp4", Path = "/library/local-video.mp4", Duration = 120 };
        file.Fingerprints.Add(new FileFingerprint { Type = "oshash", Value = "1a2b" });
        video.Files.Add(file);

        var gathered = await service.GatherResearchCandidatesAsync(video, null, null, TestContext.Current.CancellationToken);

        Assert.Empty(gathered.SourceErrors);
        Assert.Empty(gathered.Candidates);
        Assert.Equal(["one.example", "two.example"], handler.Hosts.Keys.Order());
    }

    private sealed class WaitsForBothServersHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _bothAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentDictionary<string, bool> Hosts { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Hosts[request.RequestUri!.Host] = true;
            if (Hosts.Count == 2)
                _bothAsked.TrySetResult();
            await _bothAsked.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{ "data": { "findVideosByVideoFingerprints": [[]], "searchVideo": [] } }""", Encoding.UTF8, "application/json"),
            };
        }
    }
}
