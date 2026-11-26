using NetworkDiagnostic.Core.Options;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Core.Services;

/// <summary>
/// Pure gating for the local alert surfaces (v2.6.0, Phase 3 item 5): the
/// Windows desktop (tray balloon) notification and the alert sound. Only
/// "important" alerts — Warning and Critical — may use either surface;
/// Informational/Healthy events (recoveries, status notes) stay in-app.
/// The gate is deliberately separate from the notifications master switch:
/// desktop notifications and the sound are local surfaces with their own
/// toggles (<see cref="NotificationSettings.DesktopNotificationsEnabled"/>
/// and <see cref="NotificationSettings.SoundOnAlert"/>), exactly as the
/// sound already was. Pure and settings-in/text-out so it is unit-testable
/// without WPF or a shell.
/// </summary>
public static class DesktopNotificationGate
{
    public static bool IsImportant(EventSeverity severity) =>
        severity is EventSeverity.Warning or EventSeverity.Critical;

    public static bool ShouldShowDesktopNotification(NotificationSettings? settings, EventSeverity severity) =>
        settings is not null && settings.DesktopNotificationsEnabled && IsImportant(severity);

    public static bool ShouldPlaySound(NotificationSettings? settings, EventSeverity severity) =>
        settings is not null && settings.SoundOnAlert && IsImportant(severity);
}
