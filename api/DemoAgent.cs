using System.Runtime.CompilerServices;
using System.Text.Json;

// A simulated hypervisor with the same commands and exit codes as the C++ agent.
// State is kept in memory and is lost when the server restarts.
public class DemoAgent : IAgent
{
    private sealed class Vm
    {
        public required string Name { get; init; }
        public required int Vcpus { get; init; }
        public required long MemoryMiB { get; init; }
        public bool Running { get; set; }
        public string Ip { get; init; } = "";
        public double Load { get; set; } = 0.2;
        public double CpuTimeNs { get; set; }
    }

    private const int MaxMachines = 10;
    private readonly object gate = new();
    private static int nextAddress = 0;  // shared, so simulated hosts do not repeat addresses
    private readonly SortedDictionary<string, Vm> machines = new(StringComparer.Ordinal);
    private DateTime lastUpdate = DateTime.UtcNow;

    public DemoAgent(params (string Name, int Vcpus, long Memory, bool Running)[] initial)
    {
        foreach (var vm in initial) Add(vm.Name, vm.Vcpus, vm.Memory, vm.Running);
    }

    public Task<AgentResult> RunAsync(params string[] arguments)
    {
        lock (gate)
        {
            Advance();
            return Task.FromResult(Execute(arguments));
        }
    }

    public async IAsyncEnumerable<string> ConsoleAsync(
        string name, [EnumeratorCancellation] CancellationToken stopping)
    {
        yield return $"[simulated console of {name}]\n";
        string[] boot = ["Booting from hard disk...", "Starting kernel", "Mounting file systems",
                         "Starting network service", "System ready"];
        for (var tick = 0; IsRunning(name); tick++)
        {
            yield return (tick < boot.Length ? boot[tick] : $"heartbeat {tick - boot.Length + 1}") + "\n";
            await Task.Delay(TimeSpan.FromSeconds(1), stopping);
        }
        yield return "[the machine is not running]\n";
    }

    private bool IsRunning(string name)
    {
        lock (gate) return machines.TryGetValue(name, out var vm) && vm.Running;
    }

    private void Add(string name, int vcpus, long memory, bool running, bool network = true) =>
        machines[name] = new Vm
        {
            Name = name, Vcpus = vcpus, MemoryMiB = memory, Running = running,
            Ip = network ? $"192.168.122.{Interlocked.Increment(ref nextAddress) % 240 + 10}" : "",
        };

    // Adds the CPU time each running VM would have used since the last call.
    private void Advance()
    {
        var now = DateTime.UtcNow;
        var seconds = (now - lastUpdate).TotalSeconds;
        lastUpdate = now;
        foreach (var vm in machines.Values.Where(v => v.Running))
        {
            vm.Load = Math.Clamp(vm.Load + (Random.Shared.NextDouble() - 0.5) * 0.12, 0.02, 0.9);
            vm.CpuTimeNs += vm.Load * vm.Vcpus * seconds * 1e9;
        }
    }

    private static AgentResult Ok(string output = "") => new(0, output, "");
    private static AgentResult Fail(int code, string message) => new(code, "", "error: " + message);

    private AgentResult Execute(string[] args)
    {
        if (args[0] == "list")
        {
            return Ok(JsonSerializer.Serialize(new
            {
                host = new { cpus = 8, memoryMiB = 16384 },
                machines = machines.Values.Select(v => new
                {
                    name = v.Name,
                    state = v.Running ? "running" : "shut off",
                    vcpus = v.Vcpus,
                    memoryMiB = v.MemoryMiB,
                    cpuTimeNs = (long)v.CpuTimeNs,
                    ip = v.Running ? v.Ip : "",
                }),
            }));
        }

        var name = args[1];
        if (args[0] == "create")
        {
            var vcpus = int.Parse(Option(args, "--vcpus"));
            var memory = long.Parse(Option(args, "--memory"));
            var disk = int.Parse(Option(args, "--disk"));
            if (vcpus is < 1 or > 64 || memory is < 128 or > 1048576 || disk is < 1 or > 2048)
                return Fail(2, "size out of range");
            if (machines.ContainsKey(name)) return Fail(4, $"a virtual machine named {name} already exists");
            if (machines.Count >= MaxMachines) return Fail(4, $"the demo is limited to {MaxMachines} machines");
            Add(name, vcpus, memory, running: false, network: !args.Contains("--no-network"));
            return Ok();
        }

        if (!machines.TryGetValue(name, out var vm)) return Fail(3, $"no virtual machine named {name}");
        switch (args[0])
        {
            case "start" when !vm.Running:
                vm.Running = true;
                return Ok();
            case "start":
                return Fail(4, $"{name} is already running");
            case "stop" when vm.Running:
                vm.Running = false;
                return Ok();
            case "restart" when vm.Running:
                vm.Load = 0.7;  // a brief spike while it boots
                return Ok();
            case "delete" when !vm.Running:
                machines.Remove(name);
                return Ok();
            case "delete":
                return Fail(4, $"{name} is running; stop it first");
            default:
                return Fail(4, $"{name} is not running");
        }
    }

    private static string Option(string[] args, string option) => args[Array.IndexOf(args, option) + 1];
}
