using SurveillanceBackend;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true)
    .AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: true);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSingleton<CaptureStorage>();
builder.Services.AddHostedService<CaptureCleanupService>();

// Register email service
builder.Services.AddSingleton<CameraAlertService>();

builder.Services.AddSingleton<MotionEmailBatchService>();

builder.Services.AddHostedService(
    sp => sp.GetRequiredService<MotionEmailBatchService>());

var app = builder.Build();

app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/api/captures", async (
    HttpRequest request,
    CaptureStorage storage,
    MotionEmailBatchService batchService,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    if (!request.HasFormContentType)
    {
        return Results.BadRequest(
            "Es muss ein Multipart-Formular mit einem Bild gesendet werden.");
    }

    var form = await request.ReadFormAsync(cancellationToken);
    var image = form.Files.GetFile("image");

    if (image is null || image.Length == 0)
    {
        return Results.BadRequest("Kein Bild empfangen.");
    }

    if (!string.Equals(
        image.ContentType,
        "image/jpeg",
        StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(
            "Es werden nur JPEG-Bilder unterstützt.");
    }

    // Get camera information
    var cameraName = form["cameraName"].ToString();
    var cameraId = form["cameraId"].ToString();

    if (string.IsNullOrWhiteSpace(cameraName))
        cameraName = "Kamera 1";

    if (string.IsNullOrWhiteSpace(cameraId))
        cameraId = "1";

    await using var imageStream = image.OpenReadStream();
    var fileName = await storage.SaveAsync(imageStream, cancellationToken);
    var filePath = Path.Combine(
        app.Environment.ContentRootPath,
        "captures",
        fileName);
    var timestamp = DateTime.Now;

    logger.LogInformation(
        "Kamerabild gespeichert: {FileName}", fileName);

    // Add camera image to the email batch
    batchService.AddCapture(new MotionCapture(
        cameraName,
        cameraId,
        timestamp,
        filePath));

    logger.LogInformation(
        "Kamerabild zur E-Mail-Sammlung hinzugefügt: {FileName}",
        fileName);

    return Results.Ok(new
    {
        fileName,
        emailQueued = true
    });
});

app.Run();

public partial class Program { }
