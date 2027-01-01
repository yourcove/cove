using Cove.Core.DTOs;
using Cove.Core.Interfaces;

namespace Cove.Data.Repositories;

/// <summary>Counts the videos a filter matches by what the last Research run stored for them.</summary>
public interface IVideoResearchBins
{
    /// <summary>
    /// One entry per kind of result that has videos. The filter's own research criteria are left out of it,
    /// so choosing one bin does not empty the others.
    /// </summary>
    Task<IReadOnlyList<ResearchBinDto>> CountAsync(VideoFilter? filter, FindFilter? findFilter, FilterExpression<VideoFilter>? expression, CancellationToken ct);
}
