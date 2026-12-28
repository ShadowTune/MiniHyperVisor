using System.Text.Json;
using Microsoft.AspNetCore.Identity;

public record User(string Name, string Role, string PasswordHash, Quota? Quota = null);

// PostgreSQL can replace the file later by implementing this.
public interface IUserStore
{
    bool Any();
    User? Find(string name);
    void Save(User user);
}

public class FileUserStore(string path) : IUserStore
{
    private readonly object gate = new();

    private List<User> Read()
    {
        lock (gate)
            return File.Exists(path)
                ? JsonSerializer.Deserialize<List<User>>(File.ReadAllText(path)) ?? []
                : [];
    }

    public bool Any() => Read().Count > 0;

    public User? Find(string name) => Read().FirstOrDefault(u => u.Name == name);

    public void Save(User user)
    {
        lock (gate)
        {
            var users = Read().Where(u => u.Name != user.Name).Append(user);
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var writer = new StreamWriter(path, options);
            writer.Write(JsonSerializer.Serialize(users));
        }
    }
}

public static class Passwords
{
    private static readonly PasswordHasher<string> Hasher = new();
    // Checked when the user does not exist, so both cases take about as long.
    private static readonly string Dummy = Hasher.HashPassword("", Guid.NewGuid().ToString());

    public static string Hash(string name, string password) => Hasher.HashPassword(name, password);

    public static bool Matches(User? user, string password)
    {
        var result = Hasher.VerifyHashedPassword(user?.Name ?? "", user?.PasswordHash ?? Dummy, password);
        return user is not null && result != PasswordVerificationResult.Failed;
    }

    // Usage: add-user NAME admin|viewer|user [VMS VCPUS MEMORY_MIB DISK_GIB]
    // The password is typed, not passed as an argument.
    public static int AddUser(IUserStore store, string[] args)
    {
        var quota = new Quota();
        var valid = args.Length is 3 or 7 && Names.IsValid(args[1]) && args[2] is "admin" or "viewer" or "user";
        if (valid && args.Length == 7)
        {
            valid = args[2] == "user" && args[3..].All(a => int.TryParse(a, out var n) && n > 0);
            if (valid) quota = new Quota(int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5]), int.Parse(args[6]));
        }
        if (!valid)
        {
            Console.Error.WriteLine("usage: add-user NAME admin|viewer|user [VMS VCPUS MEMORY_MIB DISK_GIB]");
            return 2;
        }
        Console.Write("Password (at least 10 characters): ");
        var password = ReadHidden();
        if (password.Length < 10)
        {
            Console.Error.WriteLine("The password is too short.");
            return 1;
        }
        store.Save(new User(args[1], args[2], Hash(args[1], password),
                            args[2] == "user" ? quota : null));
        Console.WriteLine($"Saved {args[2]} {args[1]}.");
        return 0;
    }

    private static string ReadHidden()
    {
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var typed = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (typed.Length > 0) typed.Length--; }
            else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
        }
        Console.WriteLine();
        return typed.ToString();
    }
}
