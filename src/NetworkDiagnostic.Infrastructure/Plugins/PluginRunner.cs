using System.Diagnostics;
using System.IO;
using System.Text;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Core.Plugins;

namespace NetworkDiagnostic.Infrastructure.Plugins;

/// <summary>
/// Outcome of one plugin run, shaped like a built-in tool result: the captured
/// text (which the tools page can append line by line), the process exit code,
/// and an <see cref="Error"/> for every case where the plugin did not run to a
/// clean exit on its own — a closed gate, a start failure, a timeout. A
/// non-zero exit code is a result, not an <see cref="Error"/>: the plugin ran,
/// it simply reported failure itself.
/// </summary>
/// <param name="ExitCode">Process exit code, or null when the process never
/// exited normally (gate refusal, start failure, or killed after a timeout).</param>
/// <param name="StandardOutput">Captured stdout, capped at
/// <see cref="PluginRunner.MaxOutputBytes"/> bytes (see
/// <see cref="StandardOutputTruncated"/>).</param>
/// <param name="StandardError">Captured stderr, capped the same way.</param>
/// <param name="TimedOut">True when the manifest timeout fired and the process
/// tree was killed.</param>
/// <param name="DurationMs">Wall-clock duration of the attempt, milliseconds.</param>
/// <param name="Error">Why the plugin did not run cleanly, or null when it ran
/// and exited (whatever its exit code).</param>
/// <param name="StandardOutputTruncated">True when stdout exceeded the capture cap.</param>
/// <param name="StandardErrorTruncated">True when stderr exceeded the capture cap.</param>
public sealed record PluginRunResult(
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    long DurationMs,
    string? Error,
    bool StandardOutputTruncated = false,
    bool StandardErrorTruncated = false)
{
    /// <summary>True when the plugin ran and exited with code 0.</summary>
    public bool Success => Error is null && !TimedOut && ExitCode == 0;

    /// <summary>True when either captured stream was truncated at the size cap.</summary>
    public bool OutputTruncated => StandardOutputTruncated || StandardErrorTruncated;

    /// <summary>Renders the result the way the built-in tools render theirs on
    /// the tools page: stdout lines, then stderr lines prefixed with
    /// <c>[stderr]</c>, then a timeout note and/or an <c>[error] …</c> line.</summary>
    public IReadOnlyList<string> ToDisplayLines()
    {
        var lines = new List<string>();
        foreach (var line in SplitLines(StandardOutput)) lines.Add(line);
        foreach (var line in SplitLines(StandardError)) lines.Add($"[stderr] {line}");
        if (TimedOut) lines.Add("[timeout] The plugin exceeded its time limit and was stopped.");
        if (Error is not null) lines.Add($"[error] {Error}");
        return lines;
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            if (line.Length > 0) yield return line;
    }
}

/// <summary>
/// Runs plugin commands fault-isolated, as child processes with no shell.
///
/// <para>Two gates, both checked before anything starts (a refusal is a result
/// with <see cref="PluginRunResult.Error"/> naming the gate, never an
/// exception):</para>
/// <list type="number">
/// <item>the master switch <see cref="PluginSettings.Enabled"/>
/// (<c>AppSettings.Plugins.Enabled</c>) must be on;</item>
/// <item>the manifest's own <c>enabled</c> flag must be on.</item>
/// </list>
///
/// <para>Execution rules: <c>{target}</c> is substituted in every argument;
/// the process starts directly (<see cref="ProcessStartInfo.UseShellExecute"/>
/// is false, arguments go through <see cref="ProcessStartInfo.ArgumentList"/>
/// so no quoting or shell injection is possible) with the plugin folder as its
/// working directory and stdout/stderr redirected; each stream is captured up
/// to <see cref="MaxOutputBytes"/> bytes (excess is drained and dropped, and
/// the truncation is noted in the result); when the manifest timeout elapses
/// the whole process tree is killed. A plugin that cannot start, crashes or is
/// killed yields an <see cref="PluginRunResult.Error"/> result — the only
/// exception ever thrown is <see cref="OperationCanceledException"/> for the
/// caller's own cancellation token.</para>
/// </summary>
public sealed class PluginRunner
{
    /// <summary>Per-stream capture cap: 256 KB. Output beyond the cap is noted
    /// as truncated in the result instead of growing memory without bound.</summary>
    public const int MaxOutputBytes = 256 * 1024;

    private readonly PluginSettings _settings;

    /// <param name="settings">The whole settings object; the runner reads its
    /// <see cref="AppSettings.Plugins"/> block on every run, so a settings save
    /// takes effect without rebuilding the runner.</param>
    public PluginRunner(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings.Plugins ?? new PluginSettings();
    }

    /// <param name="settings">The plugin settings block, read on every run.</param>
    public PluginRunner(PluginSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>Creates a runner with default (disabled) plugin settings —
    /// every run is refused by the master-switch gate.</summary>
    public PluginRunner() : this(new PluginSettings()) { }

    /// <summary>The plugin settings this runner gates on.</summary>
    public PluginSettings Settings => _settings;

    /// <summary>
    /// Pure <c>{target}</c> substitution: returns a new list with every
    /// occurrence of <see cref="PluginManifest.TargetPlaceholder"/> in every
    /// argument replaced by <paramref name="target"/> (an empty string when
    /// null). Arguments without the placeholder pass through unchanged.
    /// </summary>
    public static IReadOnlyList<string> SubstituteTarget(IEnumerable<string>? args, string? target)
    {
        if (args is null) return [];
        var replacement = target ?? string.Empty;
        return args.Select(a => SubstituteTarget(a, replacement)).ToList();
    }

    /// <summary>Single-argument form of <see cref="SubstituteTarget(IEnumerable{string}, string)"/>.</summary>
    public static string SubstituteTarget(string? arg, string? target) =>
        (arg ?? string.Empty).Replace(PluginManifest.TargetPlaceholder, target ?? string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// Runs the plugin described by <paramref name="descriptor"/> against
    /// <paramref name="target"/> (substituted for <c>{target}</c> in the
    /// manifest arguments). See the class remarks for the gates and the
    /// fault-isolation contract.
    /// </summary>
    public async Task<PluginRunResult> RunAsync(PluginDescriptor descriptor, string? target, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        PluginRunResult Finish(int? exitCode, string stdout, string stderr, bool timedOut, string? error,
            bool stdoutTruncated = false, bool stderrTruncated = false) =>
            new(exitCode, stdout, stderr, timedOut, stopwatch.ElapsedMilliseconds, error, stdoutTruncated, stderrTruncated);

        if (descriptor is null)
            return Finish(null, string.Empty, string.Empty, false, "Plugin descriptor is null.");
        var manifest = descriptor.Manifest;
        if (manifest is null)
        {
            var reason = descriptor.Errors.Count > 0 ? string.Join(" ", descriptor.Errors) : "The manifest did not validate.";
            return Finish(null, string.Empty, string.Empty, false,
                $"Plugin at '{descriptor.SourcePath}' cannot run: {reason}");
        }
        var validation = manifest.Validate();
        if (validation.Count > 0)
            return Finish(null, string.Empty, string.Empty, false,
                $"Plugin '{manifest.Id}' cannot run: {string.Join(" ", validation)}");

        // Gate 1: the master switch.
        if (!_settings.Enabled)
            return Finish(null, string.Empty, string.Empty, false,
                "Plugin execution is disabled: the master switch AppSettings.Plugins.Enabled is false. " +
                $"Enable plugins in Settings before running '{manifest.Id}'.");
        // Gate 2: the manifest's own opt-in.
        if (!manifest.Enabled)
            return Finish(null, string.Empty, string.Empty, false,
                $"Plugin '{manifest.Id}' is disabled: its manifest 'enabled' flag is false. " +
                "Set \"enabled\": true in the plugin manifest to allow it to run.");

        var timeoutSeconds = Math.Clamp(manifest.TimeoutSeconds,
            PluginManifest.MinTimeoutSeconds, PluginManifest.MaxTimeoutSeconds);
        var args = SubstituteTarget(manifest.Args, target);
        var workingDirectory = ResolveWorkingDirectory(descriptor);

        var startInfo = new ProcessStartInfo
        {
            FileName = manifest.Command,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        if (workingDirectory is not null) startInfo.WorkingDirectory = workingDirectory;

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            // Missing executable, permission denied, bad working directory, …
            return Finish(null, string.Empty, string.Empty, false,
                $"Plugin '{manifest.Id}' failed to start (command '{manifest.Command}'): {ex.Message}");
        }

        var stdoutTask = ReadCappedAsync(process.StandardOutput.BaseStream);
        var stderrTask = ReadCappedAsync(process.StandardError.BaseStream);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            // Drain whatever was captured before the kill; the streams close
            // when the process dies, so these complete promptly.
            var (outText, outTrunc) = await AwaitCaptureAsync(stdoutTask);
            var (errText, errTrunc) = await AwaitCaptureAsync(stderrTask);
            ct.ThrowIfCancellationRequested();
            timedOut = true;
            return Finish(null, outText, errText, true,
                $"Plugin '{manifest.Id}' timed out after {timeoutSeconds} second(s) and its process tree was killed.",
                outTrunc, errTrunc);
        }
        catch (Exception ex)
        {
            KillTree(process);
            // v2.5 audit fix: drain the capture tasks here too (the timeout
            // branch already did) — returning without awaiting them let the
            // process disposal fault them unobserved.
            var (outText, _) = await AwaitCaptureAsync(stdoutTask);
            var (errText, _) = await AwaitCaptureAsync(stderrTask);
            return Finish(null, outText, errText, false,
                $"Plugin '{manifest.Id}' failed while running: {ex.Message}");
        }

        var (stdout, stdoutTruncated) = await AwaitCaptureAsync(stdoutTask);
        var (stderr, stderrTruncated) = await AwaitCaptureAsync(stderrTask);
        return Finish(process.ExitCode, stdout, stderr, timedOut, null, stdoutTruncated, stderrTruncated);
    }

    /// <summary>The plugin folder (the manifest's directory) is the child's
    /// working directory, so manifests can reference sibling scripts with
    /// relative paths. Falls back to the resolved configured folder, then to
    /// no explicit directory when neither exists.</summary>
    private string? ResolveWorkingDirectory(PluginDescriptor descriptor)
    {
        if (!string.IsNullOrWhiteSpace(descriptor.SourcePath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(descriptor.SourcePath));
            if (dir is not null && Directory.Exists(dir)) return dir;
        }
        var configured = PluginCatalog.ResolveFolder(_settings.Folder);
        return Directory.Exists(configured) ? configured : null;
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // Already exited (or exiting) between the check and the kill.
        }
        try { process.WaitForExit(5000); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static async Task<(string Text, bool Truncated)> AwaitCaptureAsync(Task<(string Text, bool Truncated)> task)
    {
        try { return await task; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return (string.Empty, false);
        }
    }

    /// <summary>Reads a stream to its end keeping only the first
    /// <see cref="MaxOutputBytes"/> bytes; the rest is drained (so the child
    /// never blocks on a full pipe) and reported via the truncated flag plus a
    /// marker line appended to the captured text.</summary>
    private static async Task<(string Text, bool Truncated)> ReadCappedAsync(Stream stream)
    {
        var buffer = new byte[8192];
        using var kept = new MemoryStream();
        var truncated = false;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory())) > 0)
        {
            if (truncated) continue;
            var remaining = MaxOutputBytes - (int)kept.Length;
            if (read <= remaining)
            {
                kept.Write(buffer, 0, read);
            }
            else
            {
                if (remaining > 0) kept.Write(buffer, 0, remaining);
                truncated = true;
            }
        }
        var text = Encoding.UTF8.GetString(kept.ToArray());
        if (truncated)
            text += $"\n[output truncated at {MaxOutputBytes / 1024} KB]";
        return (text, truncated);
    }
}
