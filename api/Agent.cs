using System.Diagnostics;

public record AgentResult(int ExitCode, string Output, string Error);

public interface IAgent
{
    Task<AgentResult> RunAsync(params string[] arguments);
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
}
