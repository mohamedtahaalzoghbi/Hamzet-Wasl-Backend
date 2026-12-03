using System.Security.Cryptography;
using System.Text;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Application.Metadata;
using HamzetWasl.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace HamzetWasl.Infrastructure.Services;

/// <summary>
/// Permanent file storage on Cloudinary. Keys keep the same shape as LocalFileStorage
/// ("public/{owner}/{guid}.jpg"), so database rows and API fields do not change.
/// Public images/videos are delivered from Cloudinary as full https URLs; private files
/// (IDs, documents, evidence) are stored as "authenticated" assets and still served
/// through the backend's short-lived signed link.
/// </summary>
public sealed class CloudinaryFileStorage : IFileStorage
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly CloudinaryOptions _cloud;
    private readonly StorageOptions _options;
    private readonly IClock _clock;

    public CloudinaryFileStorage(IOptions<CloudinaryOptions> cloud, IOptions<StorageOptions> options, IClock clock)
    {
        _cloud = cloud.Value;
        _options = options.Value;
        _clock = clock;
        if (string.IsNullOrWhiteSpace(_options.SigningKey) || _options.SigningKey.Length < 32)
        {
            throw new InvalidOperationException(
                "Storage:SigningKey is required and must be at least 32 characters. " +
                "Set it through the environment variable Storage__SigningKey.");
        }
    }

    public async Task<StoredFile> SaveAsync(FileUpload file, FileCategory category, Guid ownerId, CancellationToken ct = default)
    {
        var rule = FileRules.For(category);
        if (file.Length <= 0)
        {
            throw AppException.Validation(new Dictionary<string, string[]> { ["file"] = ["الملف فارغ."] });
        }

        if (file.Length > rule.MaxBytes)
        {
            throw new AppException(413, ErrorCodes.FileTooLarge);
        }

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!rule.Extensions.Contains(extension) || !rule.ContentTypes.Contains(file.ContentType))
        {
            throw new AppException(400, ErrorCodes.FileTypeNotAllowed);
        }

        // Size is capped by the rule above (max 10 MB / video limit), so buffering is bounded.
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int count;
        while ((count = await file.Content.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + count > file.Length) break;
            buffer.Write(chunk, 0, count);
        }

        if (buffer.Length != file.Length)
        {
            throw new AppException(400, ErrorCodes.ValidationError);
        }

        var bytes = buffer.ToArray();
        if (!FileRules.MatchesMagicBytes(category, bytes.AsSpan(0, Math.Min(16, bytes.Length))))
        {
            throw new AppException(400, ErrorCodes.FileTypeNotAllowed);
        }

        var key = $"{Folder(category)}/{ownerId:N}/{Guid.NewGuid():N}{extension}";
        var rt = ResourceType(key);
        var type = DeliveryType(key);
        var publicId = PublicId(key);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

        var signed = new SortedDictionary<string, string>
        {
            ["public_id"] = publicId,
            ["timestamp"] = timestamp,
            ["type"] = type
        };

        using var form = new MultipartFormDataContent();
        foreach (var kv in signed) form.Add(new StringContent(kv.Value), kv.Key);
        form.Add(new StringContent(_cloud.ApiKey), "api_key");
        form.Add(new StringContent(Sign(signed)), "signature");
        form.Add(new ByteArrayContent(bytes), "file", Path.GetFileName(key));

        using var response = await Http.PostAsync($"https://api.cloudinary.com/v1_1/{_cloud.CloudName}/{rt}/upload", form, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Cloudinary upload failed with status {(int)response.StatusCode}.");
        }

        return new StoredFile(key, file.FileName, file.ContentType, file.Length);
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        var signed = new SortedDictionary<string, string>
        {
            ["public_id"] = PublicId(key),
            ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
            ["type"] = DeliveryType(key)
        };
        using var form = new MultipartFormDataContent();
        foreach (var kv in signed) form.Add(new StringContent(kv.Value), kv.Key);
        form.Add(new StringContent(_cloud.ApiKey), "api_key");
        form.Add(new StringContent(Sign(signed)), "signature");

        using var response = await Http.PostAsync(
            $"https://api.cloudinary.com/v1_1/{_cloud.CloudName}/{ResourceType(key)}/destroy", form, ct);
        // A missing file is already deleted; a real failure must surface so retention cleanup retries.
        if (!response.IsSuccessStatusCode && (int)response.StatusCode != 404)
        {
            throw new InvalidOperationException($"Cloudinary delete failed with status {(int)response.StatusCode}.");
        }
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Contains("..", StringComparison.Ordinal)) return null;

        HttpResponseMessage response;
        if (DeliveryType(key) == "upload")
        {
            response = await Http.GetAsync(DeliveryUrl(key), HttpCompletionOption.ResponseHeadersRead, ct);
        }
        else
        {
            var rt = ResourceType(key);
            var signed = new SortedDictionary<string, string>
            {
                ["public_id"] = PublicId(key),
                ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                ["type"] = "authenticated"
            };
            if (rt != "raw") signed["format"] = Path.GetExtension(key).TrimStart('.');
            var query = string.Join("&", signed.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"))
                        + $"&api_key={Uri.EscapeDataString(_cloud.ApiKey)}&signature={Uri.EscapeDataString(Sign(signed))}";
            response = await Http.GetAsync(
                $"https://api.cloudinary.com/v1_1/{_cloud.CloudName}/{rt}/download?{query}",
                HttpCompletionOption.ResponseHeadersRead, ct);
        }

        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            return null;
        }

        var memory = new MemoryStream();
        await using (var body = await response.Content.ReadAsStreamAsync(ct)) await body.CopyToAsync(memory, ct);
        response.Dispose();
        memory.Position = 0;
        return memory;
    }

    public string GetPublicUrl(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("public/", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return DeliveryUrl(key);
    }

    public SignedFileUrl CreateSignedUrl(string key, TimeSpan lifetime)
    {
        if (lifetime > LocalFileStorage.MaxSignedLifetime) lifetime = LocalFileStorage.MaxSignedLifetime;
        var expires = _clock.UtcNow.Add(lifetime);
        var expiresUnix = new DateTimeOffset(expires).ToUnixTimeSeconds();
        var url = $"/api/v1/files?key={Uri.EscapeDataString(key)}&expires={expiresUnix}&signature={Uri.EscapeDataString(SignKey(key, expiresUnix))}";
        return new SignedFileUrl(url, expires);
    }

    public bool ValidateSignedUrl(string key, long expiresUnix, string signature)
    {
        if (expiresUnix < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return false;
        var expected = Encoding.UTF8.GetBytes(SignKey(key, expiresUnix));
        var provided = Encoding.UTF8.GetBytes(signature);
        return expected.Length == provided.Length && CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    private string SignKey(string key, long expiresUnix)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.SigningKey));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{key}|{expiresUnix}"));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private string Sign(SortedDictionary<string, string> parameters)
    {
        var toSign = string.Join("&", parameters.Select(kv => $"{kv.Key}={kv.Value}")) + _cloud.ApiSecret;
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(toSign))).ToLowerInvariant();
    }

    private string DeliveryUrl(string key) =>
        $"https://res.cloudinary.com/{_cloud.CloudName}/{ResourceType(key)}/upload/{key}";

    public static string ResourceType(string key) => Path.GetExtension(key).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".webp" => "image",
        ".mp4" or ".webm" or ".mp3" or ".m4a" or ".ogg" or ".wav" => "video",
        _ => "raw"
    };

    // Images and videos are addressed without the extension; raw files keep it in the public id.
    public static string PublicId(string key) =>
        ResourceType(key) == "raw" ? key : key[..^Path.GetExtension(key).Length];

    public static string DeliveryType(string key) =>
        key.StartsWith("public/", StringComparison.Ordinal) ? "upload" : "authenticated";

    private static string Folder(FileCategory category) => category switch
    {
        FileCategory.PublicImage => "public",
        FileCategory.PublicVideo => "public",
        FileCategory.OrganizationDocument => "organization-documents",
        FileCategory.VerificationEvidence => "verification-evidence",
        FileCategory.Audio => "audio",
        FileCategory.Video => "video",
        _ => "other"
    };
}
