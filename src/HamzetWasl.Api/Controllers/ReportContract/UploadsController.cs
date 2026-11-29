using System.Text.Json.Serialization;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HamzetWasl.Api.Controllers.ReportContract;

public sealed record UploadResultBody(string Url, [property: JsonPropertyName("file_id")] string FileId);

/// <summary>POST /uploads: one upload endpoint for every purpose of the sign-up and posting flows.</summary>
[Authorize]
[Route("api/v1/uploads")]
public sealed class UploadsController(IFileStorage storage) : ApiControllerBase
{
    /// <summary>[Bearer] Uploads a file (multipart: file, purpose = logo|cover|commercial_reg|tax_card|address_proof|license|id_front|id_back|selfie|post_media) and returns { url, file_id }. Images for logo, cover and post media get a public URL; identity and company documents get a signed URL that expires after 10 minutes (ask GET /files/link for a fresh one).</summary>
    [HttpPost]
    [EnableRateLimiting("uploads")]
    [RequestSizeLimit(12 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 12 * 1024 * 1024)]
    [ProducesResponseType(typeof(ApiResponse<UploadResultBody>), StatusCodes.Status201Created)]
    public async Task<ActionResult<ApiResponse<UploadResultBody>>> Upload(IFormFile file, [FromForm] string purpose, CancellationToken ct)
    {
        if (file is null || file.Length == 0) throw Support.Invalid("file", "الملف مطلوب.");
        var isVideo = (file.ContentType ?? string.Empty).StartsWith("video/", StringComparison.OrdinalIgnoreCase);
        var category = (purpose ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "logo" or "cover" => FileCategory.PublicImage,
            "post_media" => isVideo ? FileCategory.PublicVideo : FileCategory.PublicImage,
            "commercial_reg" or "tax_card" or "address_proof" or "license" => FileCategory.OrganizationDocument,
            "id_front" or "id_back" or "selfie" => FileCategory.VerificationEvidence,
            _ => throw Support.Invalid("purpose", "الغرض غير معروف.")
        };

        var owner = CurrentUserId;

        await using var stream = file.OpenReadStream();
        using var upload = new FileUpload(stream, file.FileName, file.ContentType ?? "application/octet-stream", file.Length);
        var stored = await storage.SaveAsync(upload, category, owner, ct);
        var url = category is FileCategory.PublicImage or FileCategory.PublicVideo
            ? storage.GetPublicUrl(stored.Key)
            : storage.CreateSignedUrl(stored.Key, TimeSpan.FromMinutes(10)).Url;
        return CreatedEnvelope(new UploadResultBody(url, stored.Key));
    }
}
