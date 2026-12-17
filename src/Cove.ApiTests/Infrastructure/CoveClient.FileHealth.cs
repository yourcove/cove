using System.Net;
using Cove.Api.Services.Health;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Infrastructure;

public sealed partial class CoveClient
{
    public Task<FileHealthCatalog> GetFileHealthCatalogAsync(CancellationToken cancellationToken = default)
        => SendAsync<FileHealthCatalog>(HttpMethod.Get, "/api/file-health/checks", null, cancellationToken);

    public Task<FileHealthRunStarted> StartFileHealthRunAsync(FileHealthRunRequest request, CancellationToken cancellationToken = default)
        => SendAsync<FileHealthRunStarted>(HttpMethod.Post, "/api/file-health/runs", request, cancellationToken);

    /// <summary>Starts a run, waiting out any run another test has in flight, and returns it once its job has finished.</summary>
    public async Task<FileHealthRunInfo> RunFileHealthChecksAsync(FileHealthRunRequest request, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        while (true)
        {
            using var attempt = new HttpRequestMessage(HttpMethod.Post, "/api/file-health/runs")
            {
                Content = System.Net.Http.Json.JsonContent.Create(request, options: ApiJson.Options),
            };
            using var response = await _client.SendAsync(attempt, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                await Task.Delay(250, timeout.Token);
                continue;
            }
            var started = await ApiResponse.ReadAsync<FileHealthRunStarted>(response, "POST /api/file-health/runs", timeout.Token);
            var job = await WaitForTerminalJobAsync(started.JobId, timeout.Token);
            if (job.Status != JobStatus.Completed)
                throw new InvalidOperationException($"File health run job '{started.JobId}' ended with status {job.Status}: {job.Error}");
            return await GetFileHealthRunAsync(started.RunId, timeout.Token);
        }
    }

    public Task<IReadOnlyList<FileHealthRunInfo>> ListFileHealthRunsAsync(int limit = 10, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<FileHealthRunInfo>>(HttpMethod.Get, $"/api/file-health/runs?limit={limit}", null, cancellationToken);

    public Task<FileHealthRunInfo> GetFileHealthRunAsync(Guid runId, CancellationToken cancellationToken = default)
        => SendAsync<FileHealthRunInfo>(HttpMethod.Get, $"/api/file-health/runs/{runId:D}", null, cancellationToken);

    public Task DeleteFileHealthRunAsync(Guid runId, CancellationToken cancellationToken = default)
        => AssertResponseAsync(HttpMethod.Delete, $"/api/file-health/runs/{runId:D}", HttpStatusCode.NoContent, cancellationToken: cancellationToken);

    public Task<FileHealthIssuePage> GetFileHealthIssuesAsync(string query, CancellationToken cancellationToken = default)
        => SendAsync<FileHealthIssuePage>(HttpMethod.Get, $"/api/file-health/issues{query}", null, cancellationToken);

    public Task<FileHealthSummary> GetFileHealthSummaryAsync(CancellationToken cancellationToken = default)
        => SendAsync<FileHealthSummary>(HttpMethod.Get, "/api/file-health/issues/summary", null, cancellationToken);

    public Task<IReadOnlyList<FileHealthIssueView>> GetEntityFileHealthIssuesAsync(string entityKind, int entityId, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<FileHealthIssueView>>(HttpMethod.Get, $"/api/file-health/entities/{entityKind}/{entityId}/issues", null, cancellationToken);

    public Task IgnoreFileHealthIssueAsync(long issueId, CancellationToken cancellationToken = default)
        => AssertResponseAsync(HttpMethod.Post, $"/api/file-health/issues/{issueId}/ignore", HttpStatusCode.NoContent, cancellationToken: cancellationToken);

    public Task RestoreFileHealthIssueAsync(long issueId, CancellationToken cancellationToken = default)
        => AssertResponseAsync(HttpMethod.Delete, $"/api/file-health/issues/{issueId}/ignore", HttpStatusCode.NoContent, cancellationToken: cancellationToken);

    public Task<FileHealthFixResult> RelinkFileHealthIssueAsync(long issueId, string newPath, CancellationToken cancellationToken = default)
        => SendAsync<FileHealthFixResult>(HttpMethod.Post, $"/api/file-health/issues/{issueId}/relink", new FileHealthRelinkRequest(newPath), cancellationToken);

    public Task<FileHealthDiagnosticsResponse> GetFileHealthDiagnosticsAsync(long issueId, bool includeNames = false, CancellationToken cancellationToken = default)
        => SendAsync<FileHealthDiagnosticsResponse>(HttpMethod.Get, $"/api/file-health/issues/{issueId}/diagnostics{(includeNames ? "?includeNames=true" : string.Empty)}", null, cancellationToken);

    public Task<FileHealthSettingsView> GetFileHealthSettingsAsync(CancellationToken cancellationToken = default)
        => SendAsync<FileHealthSettingsView>(HttpMethod.Get, "/api/file-health/settings", null, cancellationToken);

    public Task<FileHealthSettingsView> SaveFileHealthSettingsAsync(FileHealthSettingsUpdate update, CancellationToken cancellationToken = default)
        => SendAsync<FileHealthSettingsView>(HttpMethod.Put, "/api/file-health/settings", update, cancellationToken);

    public Task<FileHealthFixResult> ApplyFileHealthFixAsync(string fixId, FileHealthFixRequest request, CancellationToken cancellationToken = default)
        => SendAsync<FileHealthFixResult>(HttpMethod.Post, $"/api/file-health/fixes/{fixId}", request, cancellationToken);
}
