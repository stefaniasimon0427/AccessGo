using System.Net;
using System.Text.Json;
using AccessGo.Api.Configuration;
using AccessGo.Api.Endpoints;
using AccessGo.Api.Exceptions;
using AccessGo.Api.Services;

var builder = WebApplication.CreateBuilder(args);

var envValues = EnvFileLoader.LoadFirstAvailable(builder.Environment.ContentRootPath);
if (envValues.Count > 0)
{
    var existingSources = builder.Configuration.Sources.ToList();
    builder.Configuration.Sources.Clear();
    builder.Configuration.AddInMemoryCollection(envValues);
    foreach (var source in existingSources)
    {
        builder.Configuration.Sources.Add(source);
    }
}

if (string.IsNullOrEmpty(builder.Configuration["ASPNETCORE_URLS"]) &&
    string.IsNullOrEmpty(builder.Configuration["urls"]))
{
    builder.WebHost.UseUrls("http://localhost:8000");
}

var settings = AppSettings.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TransitService>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (settings.Origins.Length > 0)
        {
            policy.WithOrigins(settings.Origins)
                .AllowCredentials()
                .WithMethods("GET", "POST", "PATCH", "DELETE", "OPTIONS")
                .WithHeaders("Authorization", "Content-Type");
        }
    });
});

builder.Services.AddHttpClient<RoutingService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("AccessGoMobilityDemo/1.0 (student accessibility project)");
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    ConnectTimeout = TimeSpan.FromSeconds(4),
    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
});

builder.Services.AddHttpClient<SupabaseService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});

var app = builder.Build();

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (ApiHttpException ex)
    {
        context.Response.StatusCode = ex.StatusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { detail = ex.Detail });
    }
    catch (BadHttpRequestException ex)
    {
        context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            detail = new[] { new { msg = ex.Message } }
        });
    }
});

app.UseCors();

app.MapCoreEndpoints();
app.MapTransitEndpoints();

app.Run();

public partial class Program;
