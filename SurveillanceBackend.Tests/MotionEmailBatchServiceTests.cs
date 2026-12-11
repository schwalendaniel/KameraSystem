using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace SurveillanceBackend.Tests;

public sealed class MotionEmailBatchServiceTests : IDisposable
{
    private readonly string _tempDirectory;
    private readonly string? _originalSmtpPassword;

    public MotionEmailBatchServiceTests()
    {
        _tempDirectory = Path.Combine(
            Path.GetTempPath(),
            $"surveillance-email-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDirectory);

        _originalSmtpPassword = Environment.GetEnvironmentVariable("CAMERA_SMTP_PASSWORD");
        Environment.SetEnvironmentVariable("CAMERA_SMTP_PASSWORD", null);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CAMERA_SMTP_PASSWORD", _originalSmtpPassword);

        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WhenSmtpFails_LogsErrorAndKeepsServiceRunning()
    {
        var imagePath = Path.Combine(_tempDirectory, "motion.jpg");
        await File.WriteAllBytesAsync(imagePath, [0xFF, 0xD8, 0xFF, 0xD9]);

        var logger = new RecordingLogger<MotionEmailBatchService>();
        var alertService = new CameraAlertService();
        using var batchService = new MotionEmailBatchService(
            alertService,
            logger,
            cooldown: TimeSpan.FromMilliseconds(20));

        await batchService.StartAsync(CancellationToken.None);

        try
        {
            batchService.AddCapture(new MotionCapture("Kamera 1", "1", DateTime.Now, imagePath));
            await logger.WaitForErrorCountAsync(1, TimeSpan.FromSeconds(15));

            Assert.NotNull(batchService.ExecuteTask);
            Assert.False(batchService.ExecuteTask!.IsCompleted);

            // Second batch verifies the background loop remained alive after the first SMTP failure.
            batchService.AddCapture(new MotionCapture("Kamera 1", "1", DateTime.Now, imagePath));
            await logger.WaitForErrorCountAsync(2, TimeSpan.FromSeconds(15));

            Assert.False(batchService.ExecuteTask.IsCompleted);
            Assert.All(logger.ErrorEntries, entry =>
            {
                Assert.NotNull(entry.Exception);
                Assert.Contains("E-Mail-Versand", entry.Message);
            });
        }
        finally
        {
            await batchService.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void CameraAlertService_ResolvesSmtpPasswordFromConfigurationWithoutEnvironmentVariable()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:SmtpPassword"] = "app-pass-from-user-secrets"
            })
            .Build();

        var alertService = new CameraAlertService(configuration);

        Assert.Equal("app-pass-from-user-secrets", alertService.ResolveSmtpPassword());
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> _entries = new();
        private readonly SemaphoreSlim _errorSignal = new(0);

        public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> ErrorEntries =>
            _entries.Where(e => e.Level == LogLevel.Error).ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _entries.Enqueue((logLevel, formatter(state, exception), exception));
            if (logLevel == LogLevel.Error)
            {
                _errorSignal.Release();
            }
        }

        public async Task WaitForErrorCountAsync(int expectedCount, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (ErrorEntries.Count < expectedCount)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero || !await _errorSignal.WaitAsync(remaining))
                {
                    throw new TimeoutException(
                        $"Expected {expectedCount} error log(s), but observed {ErrorEntries.Count}.");
                }
            }
        }
    }
}
