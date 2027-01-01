using Cove.Api.Middleware;
using Cove.Api.Services;
using Cove.Api.Http;
using Cove.Core.DTOs;
using Cove.Core.Enums;
using Cove.Core.Events;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.Tests;

public class EntityEventFilterTests
{
    [Fact]
    public async Task SuccessfulAudioUpdatePublishesAudioUpdated()
    {
        var published = await ExecuteAsync(
            controller: "Audios",
            action: "Update",
            routeId: 17,
            result: new OkResult());

        var evt = Assert.Single(published);
        Assert.Equal(EventType.AudioUpdated, evt.Type);
        Assert.Equal("audio", evt.EntityType);
        Assert.Equal(17, evt.EntityId);
    }

    [Fact]
    public async Task NotFoundUpdatePublishesNothing()
    {
        var published = await ExecuteAsync(
            controller: "Videos",
            action: "Update",
            routeId: 404,
            result: new NotFoundResult());

        Assert.Empty(published);
    }

    [Fact]
    public async Task BulkUpdatePublishesOnlyResultEntityIdsInsteadOfZero()
    {
        var published = await ExecuteAsync(
            controller: "Videos",
            action: "BulkUpdate",
            result: new OkObjectResult(new BulkUpdateResult([4])),
            actionArguments: new Dictionary<string, object?>
            {
                ["dto"] = new BulkVideoUpdateDto { Ids = [4, 4, 999], Organized = true },
            });

        Assert.Equal([4], published.Select(evt => evt.EntityId).ToArray());
        Assert.All(published, evt => Assert.Equal(EventType.VideoUpdated, evt.Type));
    }

    [Fact]
    public async Task BulkDeletePublishesOnlyDeletedEntityIds()
    {
        var published = await ExecuteAsync(
            controller: "Tags",
            action: "BulkDelete",
            result: new OkObjectResult(new BulkDeleteResult([8, 12])),
            actionArguments: new Dictionary<string, object?>
            {
                ["dto"] = new BatchDeleteDto([8, 12, 999]),
            });

        Assert.Equal([8, 12], published.Select(evt => evt.EntityId).Order().ToArray());
        Assert.All(published, evt => Assert.Equal(EventType.TagDeleted, evt.Type));
    }

    [Fact]
    public async Task NoContentBulkDeletePublishesOnlyResultEntityIds()
    {
        var published = await ExecuteAsync(
            controller: "Audios",
            action: "BulkDelete",
            result: new EntityMutationNoContentResult([8]),
            actionArguments: new Dictionary<string, object?>
            {
                ["dto"] = new BatchDeleteDto([8, 999]),
            });

        var evt = Assert.Single(published);
        Assert.Equal(EventType.AudioDeleted, evt.Type);
        Assert.Equal(8, evt.EntityId);
    }

    [Fact]
    public async Task AcceptedBulkDeletionJobPublishesNothingUntilTheJobCommitsEntities()
    {
        var published = await ExecuteAsync(
            controller: "Videos",
            action: "DestroyBatch",
            result: new AcceptedResult((string?)null, new BulkDeletionJobStart("delete-job", 2)),
            actionArguments: new Dictionary<string, object?>
            {
                ["dto"] = new BatchDeleteDto([8, 12]),
            });

        Assert.Empty(published);
    }

    // The parameter of every real bulk edit action, so a new field or a new bulk edit endpoint is covered here.
    private static IEnumerable<(string Controller, Type Request)> BulkUpdateActions()
        => typeof(EntityEventFilter).Assembly.GetTypes()
            .Where(type => typeof(ControllerBase).IsAssignableFrom(type))
            .Select(type => (Controller: type.Name[..^"Controller".Length], Action: type.GetMethod("BulkUpdate")))
            .Where(item => item.Action != null)
            .Select(item => (item.Controller, item.Action!.GetParameters()[0].ParameterType));

    public static TheoryData<string, string, bool> BulkUpdateFields()
    {
        string[] perUser = ["Rating", "Favorite", "SaveForLater"];
        var data = new TheoryData<string, string, bool>();
        foreach (var (controller, request) in BulkUpdateActions())
            foreach (var property in request.GetProperties().Where(property => property.Name != "Ids" && property.PropertyType != typeof(BulkUpdateMode)))
                data.Add(controller, property.Name, !perUser.Contains(property.Name));
        return data;
    }

    [Fact]
    public void EveryLibraryTypeHasABulkUpdateAction()
        => Assert.Equal(
            ["Audios", "Galleries", "Groups", "Images", "Performers", "Studios", "Tags", "Texts", "Videos"],
            BulkUpdateActions().Select(item => item.Controller).Order());

    // Everything that is not known to belong to the current user announces the items, also a field added later.
    [Theory]
    [MemberData(nameof(BulkUpdateFields))]
    public async Task BulkUpdateOfOneFieldPublishesUnlessTheFieldBelongsToTheCurrentUser(string controller, string field, bool publishes)
    {
        var requestType = BulkUpdateActions().Single(item => item.Controller == controller).Request;
        var request = Activator.CreateInstance(requestType)!;
        requestType.GetProperty("Ids")!.SetValue(request, new List<int> { 4 });
        var property = requestType.GetProperty(field)!;
        property.SetValue(request, SampleValue(property.PropertyType));

        Assert.Equal(publishes ? [4] : [], await BulkUpdatedIdsAsync(controller, request));
    }

    [Fact]
    public async Task BulkUpdateModeAloneAndEmptyClearFieldsDoNotChangeTheItems()
    {
        Assert.Empty(await BulkUpdatedIdsAsync("Videos", new BulkVideoUpdateDto
        {
            Ids = [4],
            Favorite = true,
            TagMode = BulkUpdateMode.Set,
            ClearFields = [],
        }));
        Assert.Empty(await BulkUpdatedIdsAsync("Videos", new BulkVideoUpdateDto { Ids = [4] }));
    }

    [Fact]
    public async Task BulkUpdateThatEmptiesAListPublishes()
        => Assert.Equal([4], await BulkUpdatedIdsAsync("Videos", new BulkVideoUpdateDto { Ids = [4], TagIds = [], TagMode = BulkUpdateMode.Set }));

    [Fact]
    public async Task BulkUpdateWithAnUnknownRequestShapePublishes()
        => Assert.Equal([4], await BulkUpdatedIdsAsync("Videos", new { Other = true }));

    private static async Task<List<int>> BulkUpdatedIdsAsync(string controller, object request)
        => (await ExecuteAsync(
            controller,
            action: "BulkUpdate",
            result: new OkObjectResult(new BulkUpdateResult([4])),
            actionArguments: new Dictionary<string, object?> { ["dto"] = request, ["ct"] = CancellationToken.None }))
            .Select(evt => evt.EntityId).ToList();

    private static object SampleValue(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
            return "value";
        if (type == typeof(List<string>))
            return new List<string> { "date" };
        if (type == typeof(VrDescriptorDto))
            return new VrDescriptorDto(VrProjection.Equirectangular, 180, VrStereoMode.SideBySide);
        return Activator.CreateInstance(type)!;
    }

    private static async Task<IReadOnlyList<EntityEvent>> ExecuteAsync(
        string controller,
        string action,
        IActionResult result,
        int? routeId = null,
        Dictionary<string, object?>? actionArguments = null)
    {
        var eventBus = new EventBus();
        var published = new List<EntityEvent>();
        using var subscription = eventBus.Subscribe<EntityEvent>(published.Add);
        using var services = new ServiceCollection()
            .AddSingleton<IEventBus>(eventBus)
            .BuildServiceProvider();
        var httpContext = new DefaultHttpContext { RequestServices = services };
        var routeData = new RouteData();
        routeData.Values["controller"] = controller;
        routeData.Values["action"] = action;
        if (routeId.HasValue)
            routeData.Values["id"] = routeId.Value;

        var actionContext = new ActionContext(httpContext, routeData, new ActionDescriptor());
        var filters = new List<IFilterMetadata>();
        var executing = new ActionExecutingContext(
            actionContext,
            filters,
            actionArguments ?? new Dictionary<string, object?>(),
            new object());
        var executed = new ActionExecutedContext(actionContext, filters, new object())
        {
            Result = result,
        };

        await new EntityEventFilter().OnActionExecutionAsync(executing, () => Task.FromResult(executed));
        return published;
    }
}
