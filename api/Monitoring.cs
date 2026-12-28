using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

// Tracks open dashboards, so the hypervisor is only polled when someone is watching.
public class Viewers
{
    private readonly ConcurrentDictionary<string, string?> connections = new();
    // The name is kept only for limited users, who each get their own filtered view.
    public void Add(string id, string? limitedUser) => connections[id] = limitedUser;
    public void Remove(string id) => connections.TryRemove(id, out _);
    public bool Any => !connections.IsEmpty;
    public IEnumerable<string> LimitedUsers => connections.Values.OfType<string>().Distinct();
}

public class MachineHub(Viewers viewers, IAgent agent, Owners owners) : Hub
{
    // Each open console is a process, so their number is limited.
    private static readonly SemaphoreSlim Consoles = new(10);

    [Authorize(Roles = "admin,user")]
    public async IAsyncEnumerable<string> ConsoleOutput(
        string name, [EnumeratorCancellation] CancellationToken stopping)
    {
        if (!Names.IsValid(name)) throw new HubException("invalid machine name");
        if (Context.User!.IsLimited() && !await Owns(name))
            throw new HubException($"no virtual machine named {name}");
        if (!await Consoles.WaitAsync(0, stopping)) throw new HubException("too many open consoles");
        try
        {
            await foreach (var text in agent.ConsoleAsync(name, stopping))
                yield return text;
        }
        finally
        {
            Consoles.Release();
        }
    }

    private async Task<bool> Owns(string name)
    {
        var result = await agent.RunAsync("list", "--json");
        return result.ExitCode == 0 &&
            owners.VisibleTo(Context.User!.Identity!.Name!, Snapshot.Parse(result.Output))
                  .Machines.Any(vm => vm.Name == name);
    }

    public override async Task OnConnectedAsync()
    {
        var limited = Context.User!.IsLimited() ? Context.User!.Identity!.Name : null;
        var group = Context.User!.IsGuest() ? "guests" : limited is null ? "all" : $"user:{limited}";
        await Groups.AddToGroupAsync(Context.ConnectionId, group);
        viewers.Add(Context.ConnectionId, limited);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        viewers.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

public record HostInfo(int Cpus, long MemoryMiB);

public record Machine(string Name, string State, int Vcpus, long MemoryMiB, long CpuTimeNs)
{
    public double CpuPercent { get; init; }  // share of this VM's own virtual CPUs
    public string Ip { get; init; } = "";
    public string Uuid { get; init; } = "";
    public string Host { get; init; } = "";
}

public record HostStatus(string Name, bool Online);

public record Snapshot(HostInfo Host, List<Machine> Machines)
{
    public List<HostStatus> Hosts { get; init; } = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static Snapshot Parse(string json) => JsonSerializer.Deserialize<Snapshot>(json, Json)!;
}

public class Monitor(IAgent agent, Viewers viewers, IHubContext<MachineHub> hub, Owners owners,
                     ILogger<Monitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var previous = new Dictionary<string, long>();
        var clock = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));

        while (await timer.WaitForNextTickAsync(stopping))
        {
            if (!viewers.Any)
            {
                previous.Clear();
                continue;
            }
            try
            {
                var result = await agent.RunAsync("list", "--json");
                if (result.ExitCode != 0) throw new InvalidOperationException(result.Error);
                var snapshot = Snapshot.Parse(result.Output);

                var seconds = clock.Elapsed.TotalSeconds;
                clock.Restart();
                var machines = snapshot.Machines.Select(vm => vm with
                {
                    CpuPercent = Percent(vm, previous, seconds),
                }).ToList();
                previous = machines.ToDictionary(vm => vm.Name, vm => vm.CpuTimeNs);

                var current = snapshot with { Machines = machines };
                await hub.Clients.Group("all").SendAsync("snapshot", current, stopping);
                await hub.Clients.Group("guests").SendAsync("snapshot", current.ForGuests(), stopping);
                foreach (var user in viewers.LimitedUsers)
                    await hub.Clients.Group($"user:{user}")
                             .SendAsync("snapshot", owners.VisibleTo(user, current), stopping);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning("Monitoring failed: {Message}", error.Message);
                previous.Clear();
                await hub.Clients.All.SendAsync("unavailable", stopping);
            }
        }
    }

    private static double Percent(Machine vm, Dictionary<string, long> previous, double seconds)
    {
        if (vm.State != "running" || !previous.TryGetValue(vm.Name, out var before) ||
            vm.CpuTimeNs < before || seconds <= 0 || vm.Vcpus <= 0)
            return 0;
        var used = (vm.CpuTimeNs - before) / 1e9;
        return Math.Round(Math.Clamp(100 * used / (seconds * vm.Vcpus), 0, 100), 1);
    }
}
