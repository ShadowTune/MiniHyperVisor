using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// Demo mode simulates the hypervisor, so it is safe to publish without a key.
var demo = config.GetValue<bool>("MH_DEMO");

var users = new FileUserStore(
    config["MH_USERS"] ?? Path.GetFullPath("../users.json", builder.Environment.ContentRootPath));
if (args is ["add-user", ..]) return Passwords.AddUser(users, args);
var owners = new Owners(
    config["MH_OWNERS"] ?? Path.GetFullPath("../owners.json", builder.Environment.ContentRootPath));
var creating = new SemaphoreSlim(1);  // so two requests cannot both pass the quota check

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
builder.Services.AddSingleton(owners);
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

machines.MapGet("/", async (ClaimsPrincipal principal) =>
{
    var result = await agent.RunAsync("list", "--json");
    if (result.ExitCode != 0) return Failure(result);
    if (!principal.IsLimited()) return Results.Content(result.Output, "application/json");
    return Results.Ok(owners.VisibleTo(principal.Identity!.Name!, Snapshot.Parse(result.Output)));
});

machines.MapPost("/", async (CreateMachine request, ClaimsPrincipal principal) =>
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

    var user = principal.Identity!.Name!;
    await creating.WaitAsync();
    try
    {
        if (principal.IsLimited())
        {
            // Negative numbers must not be allowed to lower the total.
            if (request.Vcpus < 1 || request.MemoryMiB < 1 || request.DiskGiB < 1) return Invalid("size out of range");
            var current = await agent.RunAsync("list", "--json");
            if (current.ExitCode != 0) return Failure(current);
            var reason = owners.Exceeds(users.Find(user)?.Quota ?? new Quota(), user,
                Snapshot.Parse(current.Output), request.Vcpus, request.MemoryMiB, request.DiskGiB);
            if (reason is not null) return Results.Problem(reason, statusCode: StatusCodes.Status403Forbidden);
        }

        var result = await agent.RunAsync([.. arguments]);
        if (result.ExitCode != 0) return Failure(result);

        if (principal.IsLimited())
        {
            var after = await agent.RunAsync("list", "--json");
            var created = after.ExitCode == 0
                ? Snapshot.Parse(after.Output).Machines.FirstOrDefault(vm => vm.Name == request.Name)
                : null;
            if (created is null) return Results.Problem("created, but ownership could not be recorded");
            owners.Add(created.Uuid, new Ownership(user, request.DiskGiB));
        }
        return Results.Created($"/api/machines/{request.Name}", new { request.Name });
    }
    finally
    {
        creating.Release();
    }
}).RequireAuthorization("manage");

machines.MapPost("/{name}/start", (string name, ClaimsPrincipal p) => Act(p, name, "start"))
    .RequireAuthorization("manage");
machines.MapPost("/{name}/stop", (string name, ClaimsPrincipal p, bool force = false) =>
    Act(p, name, "stop", force ? ["--force"] : [])).RequireAuthorization("manage");
machines.MapPost("/{name}/restart", (string name, ClaimsPrincipal p) => Act(p, name, "restart"))
    .RequireAuthorization("manage");
machines.MapDelete("/{name}", (string name, ClaimsPrincipal p, bool deleteDisk = false) =>
    // A limited user's disks are always removed, or they would escape the disk quota.
    Act(p, name, "delete", deleteDisk || p.IsLimited() ? ["--yes", "--delete-disk"] : ["--yes"]))
    .RequireAuthorization("manage");

app.MapHub<MachineHub>("/hubs/machines").RequireAuthorization();

app.Run();
return 0;

async Task<IResult> Act(ClaimsPrincipal principal, string name, string command, params string[] options)
{
    if (!Names.IsValid(name)) return Invalid("invalid machine name");
    if (principal.IsLimited())
    {
        var current = await agent.RunAsync("list", "--json");
        if (current.ExitCode != 0) return Failure(current);
        // Someone else's machine looks the same as one that does not exist.
        if (!owners.VisibleTo(principal.Identity!.Name!, Snapshot.Parse(current.Output))
                   .Machines.Any(vm => vm.Name == name))
            return Results.Problem($"no virtual machine named {name}", statusCode: StatusCodes.Status404NotFound);
    }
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
