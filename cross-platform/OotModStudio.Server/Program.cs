using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using OotModStudio.Server.Endpoints;
using OotModStudio.Server.Services;

// Parse CLI flags: --port <int> (default 0 = ephemeral), --parent-pid <int>, --no-stdin-watch
int requestedPort = 0;
int? parentPid = null;
bool watchStdin = true;

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p)) { requestedPort = p; i++; }
    else if (args[i] == "--parent-pid" && i + 1 < args.Length && int.TryParse(args[i + 1], out int pp)) { parentPid = pp; i++; }
    else if (args[i] == "--no-stdin-watch") { watchStdin = false; }
}

string? authToken = Environment.GetEnvironmentVariable("OMS_AUTH_TOKEN");
if (string.IsNullOrWhiteSpace(authToken))
    authToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
byte[] expectedTokenBytes = Encoding.UTF8.GetBytes(authToken);

var builder = WebApplication.CreateBuilder(args);

// Route all framework logs to stderr so stdout carries ONLY the single JSON ready handshake line.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(opts => opts.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Listen(IPAddress.Loopback, requestedPort);
});

builder.Services.AddCors(opts =>
{
    opts.AddDefaultPolicy(policy =>
    {
        policy
            .WithOrigins(
                "tauri://localhost",
                "http://tauri.localhost",
                "https://tauri.localhost",
                "http://localhost:1420",
                "http://localhost:5173",
                "http://127.0.0.1:1420",
                "http://127.0.0.1:5173")
            .AllowAnyMethod()
            .WithHeaders("Authorization", "Content-Type", "If-None-Match", "Accept")
            .WithExposedHeaders("ETag", "X-Oms-Srgb", "X-Oms-Red-Mask");
    });
});

builder.Services.AddSingleton<EventBus>();
builder.Services.AddSingleton<JobManager>();
builder.Services.AddSingleton<StudioHost>();

var app = builder.Build();

// Convert domain exceptions into clean JSON errors instead of HTML pages.
app.Use(async (ctx, next) =>
{
    try
    {
        await next();
    }
    catch (FileNotFoundException ex)
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
    catch (ArgumentException ex)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
    catch (InvalidOperationException ex)
    {
        ctx.Response.StatusCode = StatusCodes.Status409Conflict;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
    catch (InvalidDataException ex)
    {
        ctx.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});

app.UseCors();

// Constant-time Bearer token authentication on all /api/* routes (+ optional ?token= fallback on GET).
app.Use(async (ctx, next) =>
{
    if (HttpMethods.IsOptions(ctx.Request.Method))
    {
        await next();
        return;
    }

    string? provided = null;
    if (ctx.Request.Headers.Authorization.FirstOrDefault() is { } authHeader
        && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        provided = authHeader["Bearer ".Length..].Trim();
    }
    else if (HttpMethods.IsGet(ctx.Request.Method)
             && ctx.Request.Query.TryGetValue("token", out var qv))
    {
        provided = qv.FirstOrDefault();
    }

    if (provided == null)
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await ctx.Response.WriteAsJsonAsync(new { error = "Missing Authorization Bearer token." });
        return;
    }

    byte[] providedBytes = Encoding.UTF8.GetBytes(provided);
    if (providedBytes.Length != expectedTokenBytes.Length
        || !CryptographicOperations.FixedTimeEquals(providedBytes, expectedTokenBytes))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await ctx.Response.WriteAsJsonAsync(new { error = "Invalid Authorization Bearer token." });
        return;
    }

    await next();
});

ApiEndpoints.MapV1(app, app.Lifetime);
M2Endpoints.MapM2(app);
M3Endpoints.MapM3(app);
M4Endpoints.MapM4(app);

// Eagerly construct StudioHost before emitting the ready line so any config/log wiring is active.
_ = app.Services.GetRequiredService<StudioHost>();

// Lifecycle watchdogs: stdin EOF (primary Tauri sidecar channel) + optional --parent-pid fallback.
if (watchStdin && Console.IsInputRedirected)
{
    _ = Task.Run(async () =>
    {
        try
        {
            var buf = new char[64];
            while (await Console.In.ReadAsync(buf, 0, buf.Length) > 0) { }
        }
        catch { }
        finally
        {
            app.Lifetime.StopApplication();
        }
    });
}

if (parentPid is { } ppid)
{
    _ = Task.Run(async () =>
    {
        while (!app.Lifetime.ApplicationStopping.IsCancellationRequested)
        {
            await Task.Delay(1000);
            try
            {
                using var p = Process.GetProcessById(ppid);
                if (p.HasExited) { app.Lifetime.StopApplication(); return; }
            }
            catch
            {
                app.Lifetime.StopApplication();
                return;
            }
        }
    });
}

await app.StartAsync();

// Resolve the actual ephemeral port and print the single-line JSON ready handshake to stdout.
var server = app.Services.GetRequiredService<IServer>();
var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
int boundPort = requestedPort;
foreach (var addr in addresses)
{
    if (Uri.TryCreate(addr, UriKind.Absolute, out var uri))
    {
        boundPort = uri.Port;
        break;
    }
}

string handshake = JsonSerializer.Serialize(new
{
    ready = true,
    port = boundPort,
    pid = Environment.ProcessId,
    protocolVersion = 1,
    platform = RuntimeInformation.RuntimeIdentifier,
});
Console.Out.WriteLine(handshake);
await Console.Out.FlushAsync();

await app.WaitForShutdownAsync();
