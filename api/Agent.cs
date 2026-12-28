using System.Diagnostics;
using System.Runtime.CompilerServices;

public record AgentResult(int ExitCode, string Output, string Error);

public interface IAgent
{
    Task<AgentResult> RunAsync(params string[] arguments);
    IAsyncEnumerable<string> ConsoleAsync(string name, CancellationToken stopping);
}

// Runs the C++ agent. Arguments are passed as a list, so no shell ever parses them.
public class Agent(string path, string uri) : IAgent
{
    public async Task<AgentResult> RunAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in (string[])["--uri", uri, .. arguments])
            info.ArgumentList.Add(argument);

        using var process = Process.Start(info)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            return new AgentResult(-1, "", "the agent did not answer in time");
        }
        return new AgentResult(process.ExitCode, await output, await error);
    }

    // Runs until the VM's console closes or the caller cancels.
    public async IAsyncEnumerable<string> ConsoleAsync(
        string name, [EnumeratorCancellation] CancellationToken stopping)
    {
        var info = new ProcessStartInfo(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in (string[])["--uri", uri, "console", name])
            info.ArgumentList.Add(argument);

        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            var buffer = new char[4096];
            int count;
            while ((count = await process.StandardOutput.ReadAsync(buffer, stopping)) > 0)
                yield return new string(buffer, 0, count);

            await process.WaitForExitAsync(stopping);
            if (process.ExitCode != 0)
                yield return "\n[" + (await error).Split('\n')[0].Replace("error: ", "") + "]\n";
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
