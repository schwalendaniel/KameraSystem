using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace SurveillanceBackend.Tests;

public sealed class CapturesEndpointTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public CapturesEndpointTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            $"surveillance-api-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseContentRoot(_tempRoot);
                if (Environment.Version.Major >= 9)
                {
                    builder.ConfigureServices(services =>
                        services.AddSingleton<IStartupFilter, RollForwardPipeWriterStartupFilter>());
                }
            });
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();

        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task PostCaptures_WithoutMultipartContentType_ReturnsBadRequest()
    {
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");

        var response = await _client.PostAsync("/api/captures", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            "Es muss ein Multipart-Formular mit einem Bild gesendet werden.",
            await response.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task PostCaptures_WithEmptyFile_ReturnsBadRequest()
    {
        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent([]);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(fileContent, "image", "empty.jpg");

        var response = await _client.PostAsync("/api/captures", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            "Kein Bild empfangen.",
            await response.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task PostCaptures_WithInvalidMimeType_ReturnsBadRequest()
    {
        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "image", "capture.png");

        var response = await _client.PostAsync("/api/captures", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            "Es werden nur JPEG-Bilder unterstützt.",
            await response.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task PostCaptures_WithValidJpeg_ReturnsOkAndPersistsFile()
    {
        byte[] jpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0xFF, 0xD9];
        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(jpegBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(fileContent, "image", "motion.jpg");

        var response = await _client.PostAsync("/api/captures", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        var fileName = payload.GetProperty("fileName").GetString();
        Assert.False(string.IsNullOrWhiteSpace(fileName));
        Assert.True(payload.GetProperty("emailQueued").GetBoolean());

        var savedPath = Path.Combine(_tempRoot, "captures", fileName!);
        Assert.True(File.Exists(savedPath));
        Assert.Equal(jpegBytes, await File.ReadAllBytesAsync(savedPath));
    }

    // TestHost 8.0 ResponseBodyPipeWriter lacks PipeWriter.UnflushedBytes when rolled forward onto .NET 9+/10.
    private sealed class RollForwardPipeWriterStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (context, requestNext) =>
                {
                    var original = context.Features.Get<IHttpResponseBodyFeature>();
                    if (original is not null)
                    {
                        var wrapped = new StreamPipeWriterResponseBodyFeature(original);
                        context.Features.Set<IHttpResponseBodyFeature>(wrapped);
                        try
                        {
                            await requestNext();
                            await wrapped.CompleteAsync();
                        }
                        finally
                        {
                            context.Features.Set(original);
                        }
                        return;
                    }

                    await requestNext();
                });

                next(app);
            };
        }
    }

    private sealed class StreamPipeWriterResponseBodyFeature : IHttpResponseBodyFeature
    {
        private readonly IHttpResponseBodyFeature _inner;
        private PipeWriter? _writer;
        private bool _completed;

        public StreamPipeWriterResponseBodyFeature(IHttpResponseBodyFeature inner)
        {
            _inner = inner;
        }

        public Stream Stream => _inner.Stream;

        public PipeWriter Writer => _writer ??= PipeWriter.Create(
            _inner.Stream,
            new StreamPipeWriterOptions(leaveOpen: true));

        public void DisableBuffering() => _inner.DisableBuffering();

        public Task StartAsync(CancellationToken cancellationToken = default) =>
            _inner.StartAsync(cancellationToken);

        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) =>
            _inner.SendFileAsync(path, offset, count, cancellationToken);

        public async Task CompleteAsync()
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            if (_writer is not null)
            {
                await _writer.CompleteAsync();
            }

            await _inner.CompleteAsync();
        }
    }
}
