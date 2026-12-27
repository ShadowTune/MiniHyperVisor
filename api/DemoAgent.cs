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
        public double Load { get; set; } = 0.2;
        public double CpuTimeNs { get; set; }
    }

    private const int MaxMachines = 10;
    private readonly object gate = new();
    private readonly SortedDictionary<string, Vm> machines = new(StringComparer.Ordinal);
    private DateTime lastUpdate = DateTime.UtcNow;

    public DemoAgent()
    {
        Add("web-server", 2, 2048, running: true);
        Add("database", 4, 4096, running: true);
        Add("build-runner", 2, 2048, running: false);
    }

    public Task<AgentResult> RunAsync(params string[] arguments)
    {
        lock (gate)
        {
            Advance();
            return Task.FromResult(Execute(arguments));
        }
    }

    private void Add(string name, int vcpus, long memory, bool running) =>
        machines[name] = new Vm { Name = name, Vcpus = vcpus, MemoryMiB = memory, Running = running };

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
            Add(name, vcpus, memory, running: false);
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
