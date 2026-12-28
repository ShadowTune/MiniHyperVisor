using System.Security.Claims;
using System.Text.Json;

public record Quota(int Machines = 3, int Vcpus = 4, long MemoryMiB = 4096, int DiskGiB = 50);
public record Ownership(string Owner, int DiskGiB);

// Remembers who created each VM. Keys are libvirt UUIDs, so reusing a name gives no access.
public class Owners(string path)
{
    private readonly object gate = new();

    public Dictionary<string, Ownership> All()
    {
        lock (gate)
            return File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, Ownership>>(File.ReadAllText(path)) ?? []
                : [];
    }

    public void Add(string uuid, Ownership ownership)
    {
        lock (gate)
        {
            var all = All();
            all[uuid] = ownership;
            File.WriteAllText(path, JsonSerializer.Serialize(all));
        }
    }

    // What one person may see of the whole picture.
    public Snapshot VisibleTo(string name, Snapshot snapshot)
    {
        var owned = All();
        return snapshot with
        {
            Machines = snapshot.Machines
                .Where(vm => owned.TryGetValue(vm.Uuid, out var o) && o.Owner == name).ToList(),
        };
    }

    // Returns why the request does not fit, or null if it does.
    public string? Exceeds(Quota quota, string name, Snapshot snapshot, int vcpus, long memory, int disk)
    {
        var owned = All();
        var mine = VisibleTo(name, snapshot).Machines;
        if (mine.Count + 1 > quota.Machines) return $"quota: at most {quota.Machines} machines";
        if (mine.Sum(vm => vm.Vcpus) + vcpus > quota.Vcpus) return $"quota: at most {quota.Vcpus} vCPUs in total";
        if (mine.Sum(vm => vm.MemoryMiB) + memory > quota.MemoryMiB)
            return $"quota: at most {quota.MemoryMiB} MiB of memory in total";
        if (mine.Sum(vm => owned[vm.Uuid].DiskGiB) + disk > quota.DiskGiB)
            return $"quota: at most {quota.DiskGiB} GiB of disk in total";
        return null;
    }
}

public static class Roles
{
    // "user" is limited to their own machines; admin and viewer see everything.
    public static bool IsLimited(this ClaimsPrincipal principal) => principal.IsInRole("user");

    // Visitors who have not signed in get statistics without addresses or internal IDs.
    public static bool IsGuest(this ClaimsPrincipal principal) => principal.IsInRole("guest");

    public static Snapshot ForGuests(this Snapshot snapshot) => snapshot with
    {
        Machines = snapshot.Machines.Select(vm => vm with { Ip = "", Uuid = "" }).ToList(),
    };
}
