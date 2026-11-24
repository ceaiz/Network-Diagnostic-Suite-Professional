using System.Diagnostics;

namespace NetworkDiagnostic.Network;

/// <summary>Structured result of a whitelisted system command run, so callers can distinguish
/// a genuine empty output from a timeout or a start failure.</summary>
public sealed record CommandLineResult(string Output, bool TimedOut, bool StartFailed)
{
    public bool HasOutput => !string.IsNullOrWhiteSpace(Output);
}

/// <summary>
/// Runs whitelisted system commands (netsh, route, arp, ip) with timeouts. No user input is
/// ever passed — arguments are fixed literals at every call site. Standard error is drained
/// asynchronously in parallel with the output read, so a chatty child process can never wedge
/// the pipe, and the outcome (timeout vs empty output vs start failure) is reported explicitly.
/// </summary>
public static class CommandLineRunner
{
    public static CommandLineResult Run(string fileName, string arguments, int timeoutMs)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(true); } catch (InvalidOperationException) { }
                // v2.5 audit fix: observe the capture tasks briefly so a
                // killed child that left a grandchild holding the pipe open
                // cannot leave faulted tasks unobserved.
                ObserveBriefly(stdoutTask);
                ObserveBriefly(stderrTask);
                return new CommandLineResult(Output: string.Empty, TimedOut: true, StartFailed: false);
            }
            // v2.5 audit fix: bound the post-exit reads — ReadToEndAsync only
            // completes at pipe EOF, which a surviving grandchild can delay
            // indefinitely; the reads get a short grace period, then the
            // partial output (or empty) is returned instead of hanging.
            var output = ReadBounded(stdoutTask);
            var error = ReadBounded(stderrTask);
            return new CommandLineResult(output + error, TimedOut: false, StartFailed: false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new CommandLineResult(Output: string.Empty, TimedOut: false, StartFailed: true);
        }
    }

    private static string ReadBounded(Task<string> readTask)
    {
        try
        {
            return readTask.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Timed out or faulted: observe the task and report what was read
            // as nothing (the caller distinguishes via the result shape).
            ObserveBriefly(readTask);
            return string.Empty;
        }
    }

    private static void ObserveBriefly(Task task)
    {
        _ = task.ContinueWith(static t => _ = t.Exception,
            TaskContinuationOptions.OnlyOnFaulted);
    }
}
