using HamzetWasl.Application.Interfaces;
using HamzetWasl.Infrastructure.Configuration;
using HamzetWasl.Infrastructure.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace HamzetWasl.UnitTests;

public sealed class CloudinaryFileStorageTests
{
    private sealed class FixedClock : IClock { public DateTime UtcNow => DateTime.UtcNow; }

    private static CloudinaryFileStorage Storage() => new(
        Options.Create(new CloudinaryOptions { CloudName = "democloud", ApiKey = "k", ApiSecret = "s" }),
        Options.Create(new StorageOptions { SigningKey = new string('k', 40) }),
        new FixedClock());

    [Fact]
    public void Public_key_becomes_full_cloudinary_url()
    {
        var url = Storage().GetPublicUrl("public/abc/def.jpg");
        Assert.Equal("https://res.cloudinary.com/democloud/image/upload/public/abc/def.jpg", url);
    }

    [Fact]
    public void Private_key_has_no_public_url()
    {
        Assert.Equal(string.Empty, Storage().GetPublicUrl("verification-evidence/abc/def.jpg"));
    }

    [Theory]
    [InlineData("public/a/b.png", "image", "public/a/b", "upload")]
    [InlineData("public/a/b.mp4", "video", "public/a/b", "upload")]
    [InlineData("verification-evidence/a/b.jpg", "image", "verification-evidence/a/b", "authenticated")]
    [InlineData("organization-documents/a/b.pdf", "raw", "organization-documents/a/b.pdf", "authenticated")]
    public void Key_mapping(string key, string resourceType, string publicId, string type)
    {
        Assert.Equal(resourceType, CloudinaryFileStorage.ResourceType(key));
        Assert.Equal(publicId, CloudinaryFileStorage.PublicId(key));
        Assert.Equal(type, CloudinaryFileStorage.DeliveryType(key));
    }

    [Fact]
    public void Signed_link_round_trips_and_stays_relative()
    {
        var s = Storage();
        var signed = s.CreateSignedUrl("organization-documents/a/b.pdf", TimeSpan.FromMinutes(5));
        Assert.StartsWith("/api/v1/files?key=", signed.Url);
        var expires = new DateTimeOffset(signed.ExpiresAt).ToUnixTimeSeconds();
        var sig = Uri.UnescapeDataString(signed.Url[(signed.Url.IndexOf("signature=", StringComparison.Ordinal) + 10)..]);
        Assert.True(s.ValidateSignedUrl("organization-documents/a/b.pdf", expires, sig));
        Assert.False(s.ValidateSignedUrl("organization-documents/a/c.pdf", expires, sig));
    }
}
