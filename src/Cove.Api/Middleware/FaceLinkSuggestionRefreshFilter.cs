using System.Diagnostics;

using Cove.Data.Services;

using Microsoft.AspNetCore.Mvc.Filters;

namespace Cove.Api.Middleware;

/// <summary>Marks a face action that is not a GET and still leaves every face and its appearances as they were.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LeavesFacesUnchangedAttribute : Attribute;

/// <summary>
/// Reports face edits to the suspicious-assignment review, and after an action that changed face links, re-scores the stored top suggestions those changes affect, before
/// the response is sent, so the faces list the client reloads next already shows them. Runs once per request
/// with every change it made, after the links are saved; a bulk link is one refresh, not one per face.
/// </summary>
public sealed class FaceLinkSuggestionRefreshFilter(ILogger<FaceLinkSuggestionRefreshFilter> logger) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next();
        var services = context.HttpContext.RequestServices;
        // Any face edit (merge, split, move, delete) can change linked faces' tracks.
        if (!HttpMethods.IsGet(context.HttpContext.Request.Method)
            && string.Equals(context.RouteData.Values["controller"]?.ToString(), "Faces", StringComparison.OrdinalIgnoreCase)
            && !context.ActionDescriptor.EndpointMetadata.OfType<LeavesFacesUnchangedAttribute>().Any())
            services.GetService<FaceAssignmentReviewRunner>()?.LinkedFacesChanged();
        var changes = services.GetService<FaceLinkChangeLog>()?.TakeAll() ?? [];
        if (changes.Count == 0 || executed.Exception is not null && !executed.ExceptionHandled || executed.Canceled)
            return;

        var timer = Stopwatch.StartNew();
        try
        {
            var refreshed = await services.GetRequiredService<FaceTopSuggestionService>()
                .RefreshAfterLinkChangesAsync(changes, context.HttpContext.RequestAborted);
            logger.LogDebug("Re-scored {Count} face suggestions after {Changes} link changes in {Elapsed} ms",
                refreshed, changes.Count, timer.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The links themselves are saved; only other faces' stored suggestions are left as they were.
            logger.LogWarning(ex, "Could not re-score face suggestions after {Changes} link changes", changes.Count);
        }
    }
}
