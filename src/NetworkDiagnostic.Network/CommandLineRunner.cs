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
                return new CommandLineResult(Output: string.Empty, TimedOut: true, StartFailed: false);
            }
            var output = stdoutTask.GetAwaiter().GetResult();
            var error = stderrTask.GetAwaiter().GetResult();
            return new CommandLineResult(output + error, TimedOut: false, StartFailed: false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new CommandLineResult(Output: string.Empty, TimedOut: false, StartFailed: true);
        }
    }
}
