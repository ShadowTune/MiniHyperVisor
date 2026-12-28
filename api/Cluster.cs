using System.Runtime.CompilerServices;
using System.Text.Json;

public record Host(string Name, IAgent Agent);

// Presents several hosts as one. It is an IAgent itself, so the rest of the API is unchanged.
public class Cluster(IReadOnlyList<Host> hosts) : IAgent
{
    private sealed record State(Host Host, Snapshot? Snapshot)
    {
        public long FreeMemory => Snapshot!.Host.MemoryMiB - Snapshot.Machines.Sum(vm => vm.MemoryMiB);
    }

    // Reads all hosts at the same time, so one slow host does not delay the others in turn.
    private async Task<State[]> ReadAsync() => await Task.WhenAll(hosts.Select(async host =>
    {
        var result = await host.Agent.RunAsync("list", "--json");
        return new State(host, result.ExitCode == 0 ? Snapshot.Parse(result.Output) : null);
    }));

    private static AgentResult Fail(int code, string message) => new(code, "", "error: " + message);

    public async Task<AgentResult> RunAsync(params string[] arguments)
    {
        var states = await ReadAsync();
        var online = states.Where(s => s.Snapshot is not null).ToList();
        if (online.Count == 0) return Fail(1, "no host can be reached");

        if (arguments[0] == "list") return new(0, Merge(states), "");

        var name = arguments[1];
        var owner = online.FirstOrDefault(s => s.Snapshot!.Machines.Any(vm => vm.Name == name));
        if (arguments[0] != "create")
            return owner is null
                ? Fail(3, $"no virtual machine named {name}")
                : await owner.Host.Agent.RunAsync(arguments);

        // An unreachable host may hold this name, or machines that count against a quota.
        if (online.Count < states.Length) return Fail(4, "a host is unreachable; creating is paused");
        if (owner is not null) return Fail(4, $"a virtual machine named {name} already exists");

        var target = Choose(online, Number(arguments, "--vcpus"), Number(arguments, "--memory"));
        return target is null
            ? Fail(4, "no host has enough free memory and CPUs")
            : await target.Host.Agent.RunAsync(arguments);
    }

    // The scheduler: of the hosts that fit, take the one with the most unallocated memory.
    // With a single host there is no choice to make, so libvirt decides what is possible.
    private State? Choose(List<State> online, long vcpus, long memory) =>
        hosts.Count == 1
            ? online[0]
            : online.Where(s => s.Snapshot!.Host.Cpus >= vcpus && s.FreeMemory >= memory)
                    .MaxBy(s => s.FreeMemory);

    private static long Number(string[] arguments, string option) =>
        long.Parse(arguments[Array.IndexOf(arguments, option) + 1]);

    private static string Merge(State[] states)
    {
        var online = states.Where(s => s.Snapshot is not null).ToList();
        var total = new HostInfo(
            online.Sum(s => s.Snapshot!.Host.Cpus), online.Sum(s => s.Snapshot!.Host.MemoryMiB));
        var machines = online
            .SelectMany(s => s.Snapshot!.Machines.Select(vm => vm with { Host = s.Host.Name }))
            .OrderBy(vm => vm.Name, StringComparer.Ordinal)
            .ToList();
        var status = states.Select(s => new HostStatus(s.Host.Name, s.Snapshot is not null)).ToList();
        return JsonSerializer.Serialize(new Snapshot(total, machines) { Hosts = status },
                                        new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    public async IAsyncEnumerable<string> ConsoleAsync(
        string name, [EnumeratorCancellation] CancellationToken stopping)
    {
        var owner = (await ReadAsync()).FirstOrDefault(
            s => s.Snapshot?.Machines.Any(vm => vm.Name == name) == true);
        if (owner is null)
        {
            yield return $"[no virtual machine named {name}]\n";
            yield break;
        }
        await foreach (var text in owner.Host.Agent.ConsoleAsync(name, stopping))
            yield return text;
    }
}
