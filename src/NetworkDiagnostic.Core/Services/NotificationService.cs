using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Services;

/// <summary>Alert notification dispatch and attempt recording.
/// Framework types only, so this lives in Core, where the existing unit-test
/// project can cover it (tests/UnitTests has no reference to Infrastructure).
/// Settings are re-read from <see cref="ISettingsService.Current"/> on every
/// send, so saving new settings in the UI takes effect without a restart.
///
/// v2.8.0: the last outbound notification channel was removed completely —
/// this service no longer sends anything over the network. What remains is
/// the observability contract built in v2.2.0/v2.3.0: every attempt (real or
/// test, including gate-blocked ones) is recorded in
/// <see cref="INotificationService.LastAttempt"/> and the diagnostics log, so
/// an alert that goes nowhere is visible instead of silent. The local alert
/// surfaces (in-app alerts, desktop notifications, alert sound) live in the
/// GUI host and are unaffected.
///
/// Fault isolation: every public method returns a
/// <see cref="NotificationResult"/> instead of throwing, so a notification
/// problem can never break the monitoring loop.
/// </summary>
public sealed class NotificationService : INotificationService
{
    private readonly ISettingsService _settings;
    private readonly AppDiagnosticsLog? _diagnostics;
    private NotificationAttempt? _lastAttempt;

    public NotificationAttempt? LastAttempt => _lastAttempt;
    public event EventHandler<NotificationAttempt>? AttemptCompleted;

    private NotificationAttempt RecordAttempt(string subject, NotificationResult result, bool isTest)
    {
        var attempt = new NotificationAttempt(DateTimeOffset.UtcNow, subject, result, isTest);
        _lastAttempt = attempt;
        try
        {
            _diagnostics?.Add(DiagnosticsCategories.Notifications,
                result.Success
                    ? $"Notification sent ({(isTest ? "test" : "real")}): {subject} via {string.Join(", ", result.ChannelsAttempted)}"
                    : $"Notification not sent ({(isTest ? "test" : "real")}): {subject} — {(result.Errors.Count > 0 ? result.Errors[0] : "no channels attempted")}");
        }
        catch { /* diagnostics must never break sending */ }
        try { AttemptCompleted?.Invoke(this, attempt); } catch { }
        return attempt;
    }

    /// <summary>Pure gate evaluation for a REAL alert: returns blocking reasons
    /// (master off; no usable channel). Empty list means a real alert would be
    /// attempted. Since v2.8.0 no outbound channel exists, so an enabled
    /// configuration still reports the no-channel reason.</summary>
    public static IReadOnlyList<string> EvaluateRealAlertGates(NotificationSettings settings)
    {
        var reasons = new List<string>();
        if (settings is null)
        {
            reasons.Add("Notification settings are unavailable.");
            return reasons;
        }
        if (!settings.Enabled)
            reasons.Add("Blocked: the master notifications switch (Notifications.Enabled) is off.");
        reasons.Add("No notification channel is enabled and configured.");
        return reasons;
    }

    /// <param name="settings">Settings source; re-read on every send.</param>
    public NotificationService(ISettingsService settings, AppDiagnosticsLog? diagnostics = null)
    {
        _settings = settings;
        _diagnostics = diagnostics;
    }

    public void Notify(NetworkEvent alert)
    {
        // Fire-and-forget: SendAsync reports failures in its result (recorded
        // by RecordAttempt), and the wrapper records anything that escapes it
        // (e.g. message construction) instead of letting it fault the
        // discarded task unobserved (v2.3.0, Task 3).
        _ = NotifySafeAsync(alert);
    }

    private async Task NotifySafeAsync(NetworkEvent alert)
    {
        try
        {
            await SendAsync(alert);
        }
        catch (Exception ex)
        {
            // A notification must never surface an exception to an event raiser.
            try
            {
                _diagnostics?.Add(DiagnosticsCategories.Notifications,
                    $"Notification dispatch failed: {ex.GetType().Name}.");
            }
            catch { /* diagnostics must never break sending */ }
        }
    }

    public Task<NotificationResult> SendAsync(NetworkEvent alert, CancellationToken ct = default)
    {
        var (subject, _) = NotificationMessage.Build(alert);
        var result = SendCore(CurrentSettings(), requireMasterSwitch: true);
        RecordAttempt(subject, result, isTest: false);
        return Task.FromResult(result);
    }

    public Task<NotificationResult> SendTestAsync(NotificationSettings? settingsOverride = null, CancellationToken ct = default)
    {
        var testEvent = NotificationMessage.BuildTestEvent();
        var (subject, _) = NotificationMessage.Build(testEvent);
        // A test is an explicit user action, so it ignores the master switch.
        var result = SendCore(settingsOverride ?? CurrentSettings(), requireMasterSwitch: false);
        RecordAttempt(subject, result, isTest: true);
        return Task.FromResult(result);
    }

    private NotificationSettings CurrentSettings()
    {
        try
        {
            // A pre-v1.7.0 settings file (or an explicit null) yields null here.
            return _settings.Current.Notifications ?? new NotificationSettings();
        }
        catch
        {
            // Unreadable settings must degrade to "send nothing", never throw.
            return new NotificationSettings();
        }
    }

    private static NotificationResult SendCore(NotificationSettings settings, bool requireMasterSwitch)
    {
        if (requireMasterSwitch && !settings.Enabled)
            return NotificationResult.MasterSwitchOff;
        // v2.8.0: no outbound channel remains, so every non-blocked attempt
        // ends here — recorded by the caller, never thrown.
        return NotificationResult.NoChannelsConfigured;
    }
}
