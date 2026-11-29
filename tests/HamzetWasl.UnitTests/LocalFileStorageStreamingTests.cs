using HamzetWasl.Application.Common;
using HamzetWasl.Infrastructure.Configuration;
using HamzetWasl.Infrastructure.Services;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using HamzetWasl.Application.Interfaces;
using Xunit;

namespace HamzetWasl.UnitTests;

public sealed class LocalFileStorageStreamingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hw-storage-" + Guid.NewGuid().ToString("N"));

    private sealed class Env(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FixedClock : IClock { public DateTime UtcNow => DateTime.UtcNow; }

    private LocalFileStorage Storage() => new(Options.Create(new StorageOptions { RootPath = "files", SigningKey = new string('k', 40) }), new Env(_root), new FixedClock());

    private static byte[] Png(int size)
    {
        var bytes = new byte[size];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        return bytes;
    }

    private int FileCount() => Directory.Exists(_root) ? Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length : 0;

    [Fact]
    public async Task A_valid_png_is_streamed_to_disk_byte_for_byte()
    {
        var data = Png(300_000);
        using var upload = new FileUpload(new MemoryStream(data), "a.png", "image/png", data.Length);
        var stored = await Storage().SaveAsync(upload, FileCategory.PublicImage, Guid.NewGuid());
        await using var read = (await Storage().OpenReadAsync(stored.Key))!;
        using var copy = new MemoryStream();
        await read.CopyToAsync(copy);
        Assert.Equal(data, copy.ToArray());
    }

    [Fact]
    public async Task Wrong_magic_bytes_write_nothing()
    {
        var data = new byte[1000];
        using var upload = new FileUpload(new MemoryStream(data), "a.png", "image/png", data.Length);
        var ex = await Assert.ThrowsAsync<AppException>(() => Storage().SaveAsync(upload, FileCategory.PublicImage, Guid.NewGuid()));
        Assert.Equal(400, ex.StatusCode);
        Assert.Equal(0, FileCount());
    }

    [Fact]
    public async Task A_stream_shorter_than_the_declared_length_is_refused_and_removed()
    {
        var data = Png(1000);
        using var upload = new FileUpload(new MemoryStream(data), "a.png", "image/png", 5000);
        await Assert.ThrowsAsync<AppException>(() => Storage().SaveAsync(upload, FileCategory.PublicImage, Guid.NewGuid()));
        Assert.Equal(0, FileCount());
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
