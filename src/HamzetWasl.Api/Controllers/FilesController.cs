using HamzetWasl.Application.Common;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers;

[Route("api/v1/files")]
public sealed class FilesController : ApiControllerBase
{
    private readonly IFileStorage _storage;

    public FilesController(IFileStorage storage) => _storage = storage;

    /// <summary>[Bearer] A fresh signed link (10 minutes) for a private file. Only the owner or an admin gets one.</summary>
    [HttpGet("link")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public IActionResult Link([FromQuery] string key)
    {
        var parts = (key ?? string.Empty).Split('/');
        if (parts.Length != 3 || key!.Contains("..", StringComparison.Ordinal) || parts[0] == "public")
            throw AppException.NotFound("الملف غير موجود.");
        var isOwner = Guid.TryParseExact(parts[1], "N", out var owner) && owner == CurrentUserId;
        if (!isOwner && !User.IsInRole(HamzetWasl.Domain.Constants.RoleNames.Admin))
            throw new AppException(403, ErrorCodes.Forbidden);
        var signed = _storage.CreateSignedUrl(key, TimeSpan.FromMinutes(10));
        return Ok(Envelope(new { url = signed.Url, expires_at = signed.ExpiresAt }));
    }

    [HttpGet]
    [AllowAnonymous]
    [Produces("application/octet-stream", "image/png", "image/jpeg", "image/webp", "application/pdf", "audio/mpeg", "video/mp4")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(
        [FromQuery] string key, [FromQuery] long expires, [FromQuery] string signature,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || !_storage.ValidateSignedUrl(key, expires, signature))
        {
            throw new AppException(401, ErrorCodes.Unauthorized, "رابط الملف غير صالح أو منتهي.");
        }

        var stream = await _storage.OpenReadAsync(key, ct);
        if (stream is null)
        {
            throw AppException.NotFound("الملف غير موجود.");
        }

        var contentType = Path.GetExtension(key).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".ogg" => "audio/ogg",
            ".wav" => "audio/wav",
            ".webm" => "video/webm",
            ".mp4" => "video/mp4",
            _ => "application/octet-stream"
        };

        Response.Headers.CacheControl = "private, no-store";
        return File(stream, contentType, enableRangeProcessing: true);
    }
}
