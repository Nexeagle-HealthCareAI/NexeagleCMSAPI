using CMSAPI.Application.Interfaces;
using CMSAPI.Data;
using CMSVideoWorker;
using Microsoft.EntityFrameworkCore;

// The CMS video worker (Marketing → Videos, script 62). Runs in its own container beside cms-api with the same env file:
// the same CMS database, the same Docs object store (Storage__…) and the same Groq key (Groq__ApiKey).
var builder = Host.CreateApplicationBuilder(args);

var sqlConn = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection missing.");
var cmsConn = builder.Configuration.GetConnectionString("CmsConnection");
if (string.IsNullOrWhiteSpace(cmsConn))
    cmsConn = System.Text.RegularExpressions.Regex.Replace(sqlConn, @"(?i)(Initial Catalog|Database)\s*=\s*[^;]+", "Initial Catalog=CMSDatabase");
builder.Services.AddDbContext<CmsDbContext>(o => o.UseSqlServer(cmsConn, sql =>
{
    sql.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null);
    sql.CommandTimeout(60);
}));

var storageReady =
    !string.IsNullOrWhiteSpace(builder.Configuration["Storage:PublicBaseUrl"] ?? builder.Configuration["Storage:Minio:PublicBaseUrl"])
    && !string.IsNullOrWhiteSpace(builder.Configuration["Storage:Minio:AccessKey"])
    && !string.IsNullOrWhiteSpace(builder.Configuration["Storage:Minio:SecretKey"]);
if (storageReady) builder.Services.AddSingleton<IDocFileStore, CMSAPI.Data.Storage.MinioDocFileStore>();
else builder.Services.AddSingleton<IDocFileStore, CMSAPI.Data.Storage.MissingDocFileStore>();

builder.Services.AddHttpClient("groq", c => c.Timeout = TimeSpan.FromMinutes(5));
builder.Services.AddSingleton<Speech>();
builder.Services.AddSingleton(new WorkerOptions
{
    WorkDir = builder.Configuration["VideoWorker:WorkDir"] is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "cms-video"),
});
builder.Services.AddHostedService<VideoWorker>();

var host = builder.Build();
host.Services.GetRequiredService<ILogger<VideoWorker>>().LogInformation(
    "CMS video worker starting. File storage: {Storage}. Speech to text: {Speech}.",
    storageReady ? "on" : "OFF (set Storage__PublicBaseUrl, Storage__Minio__AccessKey, Storage__Minio__SecretKey)",
    host.Services.GetRequiredService<Speech>().Configured ? "on" : "OFF (set Groq__ApiKey)");
host.Run();
