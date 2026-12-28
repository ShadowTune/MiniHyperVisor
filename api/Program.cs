var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// Demo mode simulates the hypervisor, so it is safe to publish without a key.
var demo = config.GetValue<bool>("MH_DEMO");

var users = new FileUserStore(
    config["MH_USERS"] ?? Path.GetFullPath("../users.json", builder.Environment.ContentRootPath));
if (args is ["add-user", ..]) return Passwords.AddUser(users, args);

// Outside demo mode there must be some way to sign in.
var apiKey = config["MH_API_KEY"] ?? "";
if (!demo && apiKey.Length is > 0 and < 16)
    throw new InvalidOperationException("MH_API_KEY must be at least 16 characters.");
if (!demo && apiKey.Length == 0 && !users.Any())
    throw new InvalidOperationException("Create a user with add-user, or set MH_API_KEY.");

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
builder.Services.AddMiniHypervisorAuth(users);
builder.Services.AddHostedService<Monitor>();

var app = builder.Build();

app.Use(async (context, next) =>
{
    // Only load scripts and styles from this server.
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'";
    await next();
});

// The page itself is public; it contains no data.
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/config.js", () =>
    Results.Content($"window.MH_DEMO = {(demo ? "true" : "false")};", "text/javascript"));

app.UseMiniHypervisorAuth(demo, apiKey);
app.MapMiniHypervisorAuth(users);

var machines = app.MapGroup("/api/machines").RequireAuthorization();

machines.MapGet("/", async () =>
{
    var result = await agent.RunAsync("list", "--json");
    return result.ExitCode == 0
        ? Results.Content(result.Output, "application/json")
        : Failure(result);
});

machines.MapPost("/", async (CreateMachine request) =>
{
    if (!Names.IsValid(request.Name)) return Invalid("invalid machine name");

    List<string> arguments =
    [
        "create", request.Name!,
        "--vcpus", request.Vcpus.ToString(),
        "--memory", request.MemoryMiB.ToString(),
        "--disk", request.DiskGiB.ToString(),
    ];
    if (!request.Network) arguments.Add("--no-network");
    if (request.Iso is not null)
    {
        // Only a plain file name is accepted, never a path.
        var iso = Path.Combine(isoDirectory, request.Iso);
        if (!Names.IsValid(request.Iso) || !File.Exists(iso)) return Invalid("unknown ISO file");
        arguments.AddRange(["--iso", iso]);
    }

    var result = await agent.RunAsync([.. arguments]);
    return result.ExitCode == 0
        ? Results.Created($"/api/machines/{request.Name}", new { request.Name })
        : Failure(result);
}).RequireAuthorization("admin");

machines.MapPost("/{name}/start", (string name) => Act(name, "start")).RequireAuthorization("admin");
machines.MapPost("/{name}/stop", (string name, bool force = false) =>
    Act(name, "stop", force ? ["--force"] : [])).RequireAuthorization("admin");
machines.MapPost("/{name}/restart", (string name) => Act(name, "restart")).RequireAuthorization("admin");
machines.MapDelete("/{name}", (string name, bool deleteDisk = false) =>
    Act(name, "delete", deleteDisk ? ["--yes", "--delete-disk"] : ["--yes"])).RequireAuthorization("admin");

app.MapHub<MachineHub>("/hubs/machines").RequireAuthorization();

app.Run();
return 0;

async Task<IResult> Act(string name, string command, params string[] options)
{
    if (!Names.IsValid(name)) return Invalid("invalid machine name");
    var result = await agent.RunAsync([command, name, .. options]);
    return result.ExitCode == 0 ? Results.NoContent() : Failure(result);
}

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
                     int DiskGiB = 10, string? Iso = null, bool Network = true);
