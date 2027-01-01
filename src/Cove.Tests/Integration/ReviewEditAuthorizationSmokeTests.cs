using System.Net;
using System.Net.Http.Json;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Tests.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cove.Tests.Integration;

[RequiresPostgres]
public sealed class ReviewEditAuthorizationSmokeTests
{
    [Fact]
    public async Task AStudioChosenInTheReview_MustBeOneTheCallerCanSee()
    {
        const int hiddenStudioId = 987_654;
        var authorization = new DeletionAuthorizationSmokeTests.CountingAuthorizationService { DeniedEntityId = hiddenStudioId };
        using var factory = new CoveWebApplicationFactory(configureTestServices: services =>
        {
            services.RemoveAll<IAuthorizationService>();
            services.AddSingleton<IAuthorizationService>(authorization);
        });
        await factory.ResetDatabaseAsync();
        factory.Services.GetRequiredService<CoveConfiguration>().Auth.Enabled = true;
        var videoId = await factory.WithDbContextAsync(async db =>
        {
            var video = new Video { Title = "Review edit video" };
            db.AddRange(video, new Studio { Id = hiddenStudioId, Name = "Hidden studio" });
            await db.SaveChangesAsync();
            return video.Id;
        });
        using var client = factory.CreateAuthenticatedClient();
        var edits = new { studioId = hiddenStudioId };

        using var import = await client.PostAsJsonAsync($"/api/videos/{videoId}/metadata-server/import",
            new { endpoint = "https://metadata.example/graphql", videoId = "remote", edits }, TestContext.Current.CancellationToken);
        using var scrape = await client.PostAsJsonAsync($"/api/scrape-attempts/{Guid.NewGuid():D}/apply",
            new { edits }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, import.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, scrape.StatusCode);
    }
}
