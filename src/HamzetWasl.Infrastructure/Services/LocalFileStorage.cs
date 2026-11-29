using System.Security.Cryptography;
using System.Text;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Application.Metadata;
using HamzetWasl.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace HamzetWasl.Infrastructure.Services;

public sealed class LocalFileStorage : IFileStorage
{
    private readonly StorageOptions _options;
    private readonly string _root;
    private readonly IClock _clock;

    public LocalFileStorage(IOptions<StorageOptions> options, IHostEnvironment environment, IClock clock)
    {
        _options = options.Value;
        _clock = clock;

        if (string.IsNullOrWhiteSpace(_options.SigningKey) || _options.SigningKey.Length < 32)
        {
            throw new InvalidOperationException(
                "Storage:SigningKey is required and must be at least 32 characters. " +
                "Set it through the environment variable Storage__SigningKey.");
        }

        _root = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.RootPath));
        Directory.CreateDirectory(_root);
    }

    public static readonly TimeSpan MaxSignedLifetime = TimeSpan.FromMinutes(10);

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

        // Check the first bytes before anything is written, then stream to disk (no copy in memory).
        var header = new byte[16];
        var read = 0;
        while (read < header.Length)
        {
            var n = await file.Content.ReadAsync(header.AsMemory(read), ct);
            if (n == 0) break;
            read += n;
        }

        if (!FileRules.MatchesMagicBytes(category, header.AsSpan(0, read)))
        {
            throw new AppException(400, ErrorCodes.FileTypeNotAllowed);
        }

        var key = $"{Folder(category)}/{ownerId:N}/{Guid.NewGuid():N}{extension}";
        var path = GetPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        long written = read;
        try
        {
            await using var target = File.Create(path);
            await target.WriteAsync(header.AsMemory(0, read), ct);
            var chunk = new byte[81920];
            int count;
            while ((count = await file.Content.ReadAsync(chunk, ct)) > 0)
            {
                written += count;
                if (written > file.Length) break;
                await target.WriteAsync(chunk.AsMemory(0, count), ct);
            }
        }
        catch
        {
            if (File.Exists(path)) File.Delete(path);
            throw;
        }

        if (written != file.Length)
        {
            if (File.Exists(path)) File.Delete(path);
            throw new AppException(400, ErrorCodes.ValidationError);
        }

        return new StoredFile(key, file.FileName, file.ContentType, file.Length);
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        // A missing file is already deleted, but a real failure must surface: the
        // retention cleanup keeps the database row and retries instead of orphaning
        // the file. Callers that treat deletion as best-effort catch the exception.
        var path = GetPath(key);
        if (File.Exists(path)) File.Delete(path);

        return Task.CompletedTask;
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default)
    {
        var path = GetPath(key);
        if (!File.Exists(path)) return Task.FromResult<Stream?>(null);
        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Task.FromResult<Stream?>(stream);
    }

    public string GetPublicUrl(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("public/", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return _options.PublicBaseUrl.TrimEnd('/') + "/" + key["public/".Length..];
    }

    public SignedFileUrl CreateSignedUrl(string key, TimeSpan lifetime)
    {
        // F-09: signed links are for sensitive files and never live longer than 10 minutes.
        if (lifetime > MaxSignedLifetime) lifetime = MaxSignedLifetime;
        var expires = _clock.UtcNow.Add(lifetime);
        var expiresUnix = new DateTimeOffset(expires).ToUnixTimeSeconds();
        var signature = Sign(key, expiresUnix);
        var url = $"/api/v1/files?key={Uri.EscapeDataString(key)}&expires={expiresUnix}&signature={Uri.EscapeDataString(signature)}";
        return new SignedFileUrl(url, expires);
    }

    public bool ValidateSignedUrl(string key, long expiresUnix, string signature)
    {
        if (expiresUnix < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return false;
        var expected = Encoding.UTF8.GetBytes(Sign(key, expiresUnix));
        var provided = Encoding.UTF8.GetBytes(signature);
        return expected.Length == provided.Length && CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    private string Sign(string key, long expiresUnix)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.SigningKey));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{key}|{expiresUnix}"));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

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

    private string GetPath(string key)
    {
        var relative = key.Replace('/', Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(_root, relative));
        var rootPrefix = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Invalid storage key.");
        }

        return path;
    }
}
