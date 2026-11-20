using NetworkDiagnostic.Core.Options;

namespace NetworkDiagnostic.Monitoring;

public sealed record MultiTargetGateResult(bool CanStart, string Reason);

/// <summary>Pure gate evaluation for multi-target monitoring (v2.2.0):
/// distinguishes why the grid cannot start, in user-facing English.</summary>
public static class MultiTargetGate
{
    public static MultiTargetGateResult Evaluate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.MultiTargetEnabled)
            return new(false, "Multi-target monitoring is off — enable it in Settings → Multi-target monitoring.");
        var targets = settings.MonitorTargets ?? [];
        if (targets.Count == 0)
            return new(false, "No multi-target targets are configured — add a target in Settings → Multi-target monitoring and Save.");
        if (targets.All(t => t is null || string.IsNullOrWhiteSpace(t.Host)))
            return new(false, "All configured multi-target targets have a blank Host — set a host for at least one target in Settings and Save.");
        return new(true, "");
    }
}
