using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

// Counts open dashboards, so the hypervisor is only polled when someone is watching.
public class Viewers
{
    private int count;
    public void Add() => Interlocked.Increment(ref count);
    public void Remove() => Interlocked.Decrement(ref count);
    public bool Any => Volatile.Read(ref count) > 0;
}

public class MachineHub(Viewers viewers, IAgent agent) : Hub
{
    // Each open console is a process, so their number is limited.
    private static readonly SemaphoreSlim Consoles = new(10);

    [Authorize(Roles = "admin")]
    public async IAsyncEnumerable<string> ConsoleOutput(
        string name, [EnumeratorCancellation] CancellationToken stopping)
    {
        if (!Names.IsValid(name)) throw new HubException("invalid machine name");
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

    public override Task OnConnectedAsync()
    {
        viewers.Add();
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        viewers.Remove();
        return base.OnDisconnectedAsync(exception);
    }
}

public record HostInfo(int Cpus, long MemoryMiB);

public record Machine(string Name, string State, int Vcpus, long MemoryMiB, long CpuTimeNs)
{
    public double CpuPercent { get; init; }  // share of this VM's own virtual CPUs
    public string Ip { get; init; } = "";
}

public record Snapshot(HostInfo Host, List<Machine> Machines);

public class Monitor(IAgent agent, Viewers viewers, IHubContext<MachineHub> hub,
                     ILogger<Monitor> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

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
                var snapshot = JsonSerializer.Deserialize<Snapshot>(result.Output, Json)!;

                var seconds = clock.Elapsed.TotalSeconds;
                clock.Restart();
                var machines = snapshot.Machines.Select(vm => vm with
                {
                    CpuPercent = Percent(vm, previous, seconds),
                }).ToList();
                previous = machines.ToDictionary(vm => vm.Name, vm => vm.CpuTimeNs);

                await hub.Clients.All.SendAsync("snapshot", snapshot with { Machines = machines }, stopping);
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
