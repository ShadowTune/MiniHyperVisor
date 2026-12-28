using System.Text.Json;

// Owner is the limited user whose machine it was at the time, if any.
public record Event(DateTime Time, string User, string Action, string Machine, string? Owner = null);

// Keeps a record of changes. Without a file path the record lives in memory only.
public class History(string? path)
{
    private const int Shown = 50;
    private readonly object gate = new();
    private readonly List<Event> events = Load(path);

    private static List<Event> Load(string? path) =>
        path is null || !File.Exists(path)
            ? []
            : File.ReadLines(path).Where(l => l.Length > 0)
                  .Select(l => JsonSerializer.Deserialize<Event>(l)!).ToList();

    public void Add(string user, string action, string machine, string? owner)
    {
        var entry = new Event(DateTime.UtcNow, user, action, machine, owner);
        lock (gate)
        {
            events.Add(entry);
            // One line per event, so a new record never rewrites old ones.
            if (path is not null) File.AppendAllText(path, JsonSerializer.Serialize(entry) + "\n");
        }
    }

    // Newest first. A user name limits the result to their actions and their machines.
    public List<Event> Recent(string? user)
    {
        lock (gate)
            return events.AsEnumerable().Reverse()
                .Where(e => user is null || e.User == user || e.Owner == user).Take(Shown).ToList();
    }
}
