using Microsoft.Extensions.Logging.Abstractions;

namespace SurveillanceBackend.Tests;

public sealed class CaptureStorageTests : IDisposable
{
    private readonly string _tempDirectory;

    public CaptureStorageTests()
    {
        _tempDirectory = Path.Combine(
            Path.GetTempPath(),
            $"surveillance-storage-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveAsync_WritesFileAtomicallyWithoutLeavingTmpFiles()
    {
        var storage = new CaptureStorage(_tempDirectory, NullLogger<CaptureStorage>.Instance);
        byte[] payload = [0xFF, 0xD8, 0xFF, 0xD9];
        await using var stream = new MemoryStream(payload);

        var fileName = await storage.SaveAsync(stream, CancellationToken.None);

        var savedPath = Path.Combine(_tempDirectory, fileName);
        Assert.True(File.Exists(savedPath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(savedPath));
        Assert.Empty(Directory.EnumerateFiles(_tempDirectory, "*.tmp"));
    }

    [Fact]
    public async Task CleanupAsync_DeletesFilesOlderThanRetentionPeriod()
    {
        var storage = new CaptureStorage(
            _tempDirectory,
            NullLogger<CaptureStorage>.Instance,
            retentionPeriod: TimeSpan.FromHours(1));

        var expiredFile = Path.Combine(_tempDirectory, "expired.jpg");
        var freshFile = Path.Combine(_tempDirectory, "fresh.jpg");
        await File.WriteAllBytesAsync(expiredFile, [1, 2, 3]);
        await File.WriteAllBytesAsync(freshFile, [4, 5, 6]);

        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(expiredFile, now - TimeSpan.FromHours(2));
        File.SetLastWriteTimeUtc(freshFile, now - TimeSpan.FromMinutes(10));

        await storage.CleanupAsync(NullLogger.Instance, CancellationToken.None);

        Assert.False(File.Exists(expiredFile));
        Assert.True(File.Exists(freshFile));
    }

    [Fact]
    public async Task CleanupAsync_WhenStorageExceedsLimit_DeletesOldestFilesFirst()
    {
        var storage = new CaptureStorage(
            _tempDirectory,
            NullLogger<CaptureStorage>.Instance,
            retentionPeriod: TimeSpan.FromHours(72),
            maximumStorageBytes: 250);

        var oldestFile = Path.Combine(_tempDirectory, "01-oldest.jpg");
        var middleFile = Path.Combine(_tempDirectory, "02-middle.jpg");
        var newestFile = Path.Combine(_tempDirectory, "03-newest.jpg");

        byte[] chunk = new byte[100];
        await File.WriteAllBytesAsync(oldestFile, chunk);
        await File.WriteAllBytesAsync(middleFile, chunk);
        await File.WriteAllBytesAsync(newestFile, chunk);

        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(oldestFile, now - TimeSpan.FromMinutes(30));
        File.SetLastWriteTimeUtc(middleFile, now - TimeSpan.FromMinutes(20));
        File.SetLastWriteTimeUtc(newestFile, now - TimeSpan.FromMinutes(10));

        await storage.CleanupAsync(NullLogger.Instance, CancellationToken.None);

        Assert.False(File.Exists(oldestFile));
        Assert.True(File.Exists(middleFile));
        Assert.True(File.Exists(newestFile));
    }
}
