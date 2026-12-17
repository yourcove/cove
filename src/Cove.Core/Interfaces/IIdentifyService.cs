using Cove.Core.DTOs;

namespace Cove.Core.Interfaces;

/// <summary>
/// Queues Cove's Research run (earlier named identify), for extensions, which can bind only Cove.Core.
/// </summary>
public interface IIdentifyService
{
    /// <summary>
    /// Queues an identify job and returns its job id, for polling through <see cref="IJobService.GetJob"/>.
    /// </summary>
    /// <remarks>
    /// Gathers each video's candidates from the selected metadata servers, scores them, and applies
    /// the best one only where its confidence reaches the threshold (the one <paramref name="options"/>
    /// names, or the configured default). A video with no candidates goes to the URL-capable scrapers.
    /// The scope is the videos <paramref name="options"/> names, or every video when it names none and
    /// when it is null.
    /// <para>
    /// Queued non-exclusive, so it runs beside a scan or generate rather than behind it. Returns once
    /// the job is queued, so a caller that needs the outcome polls the job rather than awaiting this.
    /// Performs no authorization, as <see cref="IScanService.StartScan"/> does not: the gate belongs
    /// on the caller's own route.
    /// </para>
    /// </remarks>
    string Start(IdentifyOptionsDto? options);
}
