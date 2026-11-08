using System.Diagnostics;

namespace NetworkDiagnostic.Network;

/// <summary>Runs whitelisted system commands (netsh, route, arp, ip) with timeouts. No user input is ever passed.</summary>
public static class CommandLineRunner
{
    public static string Run(string fileName, string arguments, int timeoutMs) => RunAsync(fileName, arguments, timeoutMs).GetAwaiter().GetResult();

    public static async Task<string> RunAsync(string fileName, string arguments, int timeoutMs, CancellationToken ct = default)
    {
        Process? process = null;
        try
        {
            process = new Process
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
            var readTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
                return await readTask;
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch (InvalidOperationException) { }
                return string.Empty;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return string.Empty;
        }
        finally { process?.Dispose(); }
    }
}
