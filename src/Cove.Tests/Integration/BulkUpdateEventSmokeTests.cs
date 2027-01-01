using System.Text;
using System.Text.Json;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Tests.Postgres;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.Tests.Integration;

/// <summary>
/// An updated event says that an item itself changed. Rating, favorite and Save for Later belong to
/// the current user, so writing only those announces no update, for one item or for a selection.
/// </summary>
[RequiresPostgres]
public sealed class BulkUpdateEventSmokeTests
{
    [Theory]
    [InlineData("videos", "video", EventType.VideoUpdated, "\"organized\":true", "rating", "favorite", "saveForLater")]
    [InlineData("images", "image", EventType.ImageUpdated, "\"organized\":true", "rating", "favorite", "saveForLater")]
    [InlineData("galleries", "gallery", EventType.GalleryUpdated, "\"organized\":true", "rating", "favorite", "saveForLater")]
    [InlineData("audios", "audio", EventType.AudioUpdated, "\"organized\":true", "saveForLater")]
    [InlineData("texts", "text", EventType.TextUpdated, "\"organized\":true", "saveForLater")]
    [InlineData("performers", "performer", EventType.PerformerUpdated, "\"country\":\"NL\"", "rating", "favorite", "saveForLater")]
    [InlineData("studios", "studio", EventType.StudioUpdated, "\"organized\":true", "rating", "favorite", "saveForLater")]
    [InlineData("tags", "tag", EventType.TagUpdated, "\"organized\":true", "rating", "favorite", "saveForLater")]
    [InlineData("groups", "group", EventType.GroupUpdated, "\"director\":\"Someone\"", "rating", "saveForLater")]
    public async Task BulkUpdate_AnnouncesItemsOnlyWhenTheItemsThemselvesChange(
        string route, string hostType, EventType updated, string itemField, params string[] perUserFields)
    {
        using var factory = new CoveWebApplicationFactory();
        await factory.ResetDatabaseAsync();
        var ids = await SeedAsync(factory, route);
        using var client = factory.CreateAuthenticatedClient();
        var events = new List<EntityEvent>();
        using var subscription = factory.Services.GetRequiredService<IEventBus>().Subscribe<EntityEvent>(evt =>
        {
            lock (events)
                events.Add(evt);
        });

        // The single-item endpoints set the standard: none of them announces the item as updated.
        Assert.Empty(await UpdatedIdsAsync(HttpMethod.Put, $"/api/engagement/{hostType}/{ids[0]}/favorite", """{"isFavorite":true}"""));
        Assert.Empty(await UpdatedIdsAsync(HttpMethod.Put, $"/api/engagement/{hostType}/{ids[0]}/rating", """{"value":60}"""));
        Assert.Contains(events, evt => evt.Type == EventType.RatingCreated && evt.EntityId == ids[0]);
        Assert.Empty(await UpdatedIdsAsync(HttpMethod.Post, "/api/me/bookmarks", $$"""{"hostType":"{{hostType}}","hostId":{{ids[0]}},"saved":true}"""));

        foreach (var field in perUserFields)
        {
            Assert.Empty(await BulkAsync(PerUser(field)));
            // A rating keeps its own event, so a subscriber can still follow it.
            if (field == "rating")
                Assert.Equal(ids, events.Where(evt => evt.Type is EventType.RatingCreated or EventType.RatingUpdated).Select(evt => evt.EntityId).Order());
        }
        var allPerUser = string.Join(',', perUserFields.Select(PerUser));
        Assert.Empty(await BulkAsync(allPerUser));

        Assert.Equal(ids, await BulkAsync(itemField));
        Assert.Equal(ids, await BulkAsync($"{allPerUser},{itemField}"));

        Task<List<int>> BulkAsync(string fields)
            => UpdatedIdsAsync(HttpMethod.Post, $"/api/{route}/bulk", $$"""{"ids":{{JsonSerializer.Serialize(ids)}},{{fields}}}""");

        async Task<List<int>> UpdatedIdsAsync(HttpMethod method, string url, string body)
        {
            lock (events)
                events.Clear();
            using var request = new HttpRequestMessage(method, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{method} {url} returned {(int)response.StatusCode}");
            lock (events)
                return events.Where(evt => evt.Type == updated).Select(evt => evt.EntityId).Order().ToList();
        }
    }

    private static string PerUser(string field) => field == "rating" ? "\"rating\":80" : $"\"{field}\":true";

    private static Task<List<int>> SeedAsync(CoveWebApplicationFactory factory, string route) => factory.WithDbContextAsync(async db =>
    {
        BaseEntity[] items = [Create("first"), Create("second")];
        db.AddRange(items);
        await db.SaveChangesAsync();
        return items.Select(item => item.Id).Order().ToList();

        BaseEntity Create(string name) => route switch
        {
            "videos" => new Video { Title = name },
            "images" => new Image { Title = name },
            "galleries" => new Gallery { Title = name },
            "audios" => new Audio { Title = name },
            "texts" => new TextDocument { Title = name },
            "performers" => new Performer { Name = name },
            "studios" => new Studio { Name = name },
            "tags" => new Tag { Name = name },
            "groups" => new Group { Name = name },
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
    });
}
