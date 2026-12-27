using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// Demo mode simulates the hypervisor, so it is safe to publish without a key.
var demo = config.GetValue<bool>("MH_DEMO");

var apiKey = config["MH_API_KEY"] ?? "";
if (!demo && apiKey.Length < 16)
    throw new InvalidOperationException("Set MH_API_KEY to at least 16 characters.");

IAgent agent = demo
    ? new DemoAgent()
    : new Agent(
        // The default is relative to this project's folder, not to the current directory.
        config["MH_AGENT"] ?? Path.GetFullPath("../build/mh-agent", builder.Environment.ContentRootPath),
        config["MH_URI"] ?? "qemu:///system");
var isoDirectory = config["MH_ISO_DIR"] ?? "/var/lib/libvirt/images";

builder.Services.AddSingleton<IAgent>(agent);
builder.Services.AddSingleton<Viewers>();
builder.Services.AddSignalR();
builder.Services.AddHostedService<Monitor>();

var app = builder.Build();

app.Use(async (context, next) =>
{
    // Only load scripts and styles from this server.
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'";
    await next();
});

// The page itself is public; it contains no data. Everything after this needs the key.
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/config.js", () =>
    Results.Content($"window.MH_DEMO = {(demo ? "true" : "false")};", "text/javascript"));

var expected = Encoding.UTF8.GetBytes(apiKey);
app.UseWhen(c => !demo && c.Request.Path != "/config.js", branch => branch.Use(async (context, next) =>
{
    var key = context.Request.Headers["X-Api-Key"].ToString();
    // Browsers cannot set custom headers on WebSockets, so SignalR sends a token instead.
    if (context.Request.Path.StartsWithSegments("/hubs"))
    {
        var bearer = context.Request.Headers.Authorization.ToString();
        key = bearer.StartsWith("Bearer ") ? bearer[7..] : context.Request.Query["access_token"].ToString();
    }
    var given = Encoding.UTF8.GetBytes(key);
    if (!CryptographicOperations.FixedTimeEquals(given, expected))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next();
}));

var machines = app.MapGroup("/api/machines");

machines.MapGet("/", async () =>
{
    var result = await agent.RunAsync("list", "--json");
    return result.ExitCode == 0
        ? Results.Content(result.Output, "application/json")
        : Failure(result);
});

machines.MapPost("/", async (CreateMachine request) =>
{
    if (!ValidName(request.Name)) return Invalid("invalid machine name");

    List<string> arguments =
    [
        "create", request.Name!,
        "--vcpus", request.Vcpus.ToString(),
        "--memory", request.MemoryMiB.ToString(),
        "--disk", request.DiskGiB.ToString(),
    ];
    if (request.Iso is not null)
    {
        // Only a plain file name is accepted, never a path.
        var iso = Path.Combine(isoDirectory, request.Iso);
        if (!ValidName(request.Iso) || !File.Exists(iso)) return Invalid("unknown ISO file");
        arguments.AddRange(["--iso", iso]);
    }

    var result = await agent.RunAsync([.. arguments]);
    return result.ExitCode == 0
        ? Results.Created($"/api/machines/{request.Name}", new { request.Name })
        : Failure(result);
});

machines.MapPost("/{name}/start", (string name) => Act(name, "start"));
machines.MapPost("/{name}/stop", (string name, bool force = false) =>
    Act(name, "stop", force ? ["--force"] : []));
machines.MapPost("/{name}/restart", (string name) => Act(name, "restart"));
machines.MapDelete("/{name}", (string name, bool deleteDisk = false) =>
    Act(name, "delete", deleteDisk ? ["--yes", "--delete-disk"] : ["--yes"]));

app.MapHub<MachineHub>("/hubs/machines");

app.Run();

async Task<IResult> Act(string name, string command, params string[] options)
{
    if (!ValidName(name)) return Invalid("invalid machine name");
    var result = await agent.RunAsync([command, name, .. options]);
    return result.ExitCode == 0 ? Results.NoContent() : Failure(result);
}

// Starting with a letter or digit also stops a name being read as an option.
static bool ValidName(string? name) =>
    name is not null && Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,62}\z");

static IResult Invalid(string message) =>
    Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);

IResult Failure(AgentResult result)
{
    var message = result.Error.Split('\n')[0].Replace("error: ", "");
    var status = result.ExitCode switch { 2 => 400, 3 => 404, 4 => 409, _ => 500 };
    if (status != 500) return Results.Problem(message, statusCode: status);

    app.Logger.LogError("Agent failed: {Message}", message);  // details stay in the log
    return Results.Problem("the hypervisor operation failed", statusCode: status);
}

record CreateMachine(string? Name, int Vcpus = 1, int MemoryMiB = 1024,
                     int DiskGiB = 10, string? Iso = null);
