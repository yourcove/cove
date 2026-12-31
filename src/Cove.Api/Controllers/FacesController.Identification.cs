using System.ComponentModel.DataAnnotations;
using Cove.Api.Imaging;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Controllers;

public sealed class FaceIdentificationForm
{
    [Required] public required IFormFile Image { get; init; }
    [Range(1, 10)] public int MaxResults { get; init; } = 5;
    [Range(0d, 1d)] public double? MinSimilarity { get; set; }
    public bool IncludeAnnotatedImage { get; set; }
}

public partial class FacesController
{
    private const int MaxUploadBytes = 10 * 1024 * 1024;
    private static readonly SemaphoreSlim IdentificationSlots = new(2);

    /// <summary>Find local performer candidates for each face in an uploaded still without importing it.</summary>
    [HttpPost("identify")]
    [Cove.Api.Middleware.LeavesFacesUnchanged]
    [RequiresPermission(Permissions.FacesRead, Permissions.PerformersRead)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadBytes + 65536)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<FaceIdentificationDto>> Identify(
        [FromForm] FaceIdentificationForm form, CancellationToken ct)
    {
        if (form.Image.Length == 0) return BadRequest("An image is required.");
        if (form.Image.Length > MaxUploadBytes) return StatusCode(413);
        var provider = serviceExchange?.GetAll<IFaceIdentificationProvider>().FirstOrDefault();
        if (provider is null) return StatusCode(503, "No face identification provider is enabled.");
        if (!await IdentificationSlots.WaitAsync(0, ct)) return StatusCode(429, "Face identification is busy.");
        try
        {
            using var jpeg = new MemoryStream();
            int width, height;
            try
            {
                using var input = form.Image.OpenReadStream();
                var header = await ImageCodec.Default.IdentifyAsync(input, ct);
                if (header.Format is not (ImageFormat.Jpeg or ImageFormat.Png or ImageFormat.Webp) || header.FrameCount != 1)
                    return BadRequest("Provide a still JPEG, PNG or WebP image.");
                if ((long)header.Width * header.Height > 16_000_000 || Math.Max(header.Width, header.Height) > 8192)
                    return StatusCode(413);
                input.Position = 0;
                using var image = await ImageCodec.Default.LoadAsync(input, cancellationToken: ct);
                image.AutoOrient();
                (width, height) = (image.Width, image.Height);
                await image.SaveAsync(jpeg, ImageOutput.Jpeg(95) with { StripMetadata = true }, ct);
                jpeg.Position = 0;
            }
            catch (ImageDecodeException)
            {
                return BadRequest("Invalid image.");
            }

            byte[]? originalJpeg = null;
            IReadOnlyList<FaceProbe> probes;
            try
            {
                probes = await provider.IdentifyAsync(jpeg, width, height, form.MinSimilarity, ct);
                if (probes.Count == 0)
                {
                    ct.ThrowIfCancellationRequested();
                    originalJpeg = jpeg.ToArray();
                    var padded = FaceIdentificationImage.AddBorder(originalJpeg, out var original);
                    using var retry = new MemoryStream(padded, writable: false);
                    var detections = await provider.IdentifyAsync(retry, width + 2 * original.X, height + 2 * original.Y,
                        form.MinSimilarity, ct);
                    probes = FaceIdentificationImage.RemoveBorder(detections, original);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Inference errors can contain private paths and response bodies.
                logger.LogWarning("Face identification failed ({Type})", ex.GetType().Name);
                if (ex is OperationCanceledException or TimeoutException)
                    return StatusCode(504, "Face identification timed out.");
                return StatusCode(503, "Face identification unavailable. Check the provider and AI server upload support.");
            }

            var faces = await ResolveIdentificationsAsync(probes, form, ct);
            var annotated = form.IncludeAnnotatedImage ? FaceIdentificationImage.Render(originalJpeg ?? jpeg.ToArray(), faces) : null;
            return Ok(new FaceIdentificationDto(width, height, faces, annotated));
        }
        finally
        {
            IdentificationSlots.Release();
        }
    }

    private async Task<IdentifiedFaceDto[]> ResolveIdentificationsAsync(
        IReadOnlyList<FaceProbe> probes, FaceIdentificationForm form, CancellationToken ct)
    {
        var ids = probes.SelectMany(p => p.Candidates).Select(c => c.FaceId).Distinct().ToArray();
        // Resolve candidates under both entity filters before grouping and applying the response limit.
        Dictionary<int, FaceIdentificationMatchDto> visible = ids.Length == 0 ? [] : await (
            from face in db.Faces.AsNoTracking()
            join performer in db.Performers on face.PerformerId equals performer.Id
            where ids.Contains(face.Id) && !face.Ignored && face.MergedIntoFaceId == null
            select new FaceIdentificationMatchDto(performer.Id, performer.Name, face.Id, 0))
            .ToDictionaryAsync(m => m.FaceId, ct);
        return probes.Select((probe, index) => new IdentifiedFaceDto(index, probe.DetectionConfidence,
            probe.BoundingBox, probe.Candidates
                .Where(c => visible.ContainsKey(c.FaceId) && c.Similarity >= (form.MinSimilarity ?? 0) && c.Similarity <= 1)
                .OrderByDescending(c => c.Similarity).ThenBy(c => c.FaceId)
                .Select(c => visible[c.FaceId] with { Similarity = c.Similarity })
                .DistinctBy(m => m.PerformerId).Take(form.MaxResults).ToArray())).ToArray();
    }
}
