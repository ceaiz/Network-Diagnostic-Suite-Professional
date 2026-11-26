using System.Media;
using System.Windows;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Services;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Windows desktop notifications + alert sound for important alerts
/// (v2.6.0, Phase 3 item 5). The desktop surface is the existing tray icon's
/// balloon tip (<see cref="TrayService.ShowBalloon"/>) — no new package:
/// the app already owns a tray icon for its whole lifetime, and a balloon
/// needs nothing more. Gating is the pure
/// <see cref="DesktopNotificationGate"/>: only Warning/Critical alerts use
/// either surface, the balloon honours
/// <c>Notifications.DesktopNotificationsEnabled</c> (default on) and the
/// sound honours the pre-existing <c>Notifications.SoundOnAlert</c>.
///
/// Null/disabled safety: the tray is attached by the composition root after
/// it is created (<see cref="AttachTray"/>); before that, in headless mode
/// (where this service is never resolved), or when there is no WPF
/// application instance, every call is a no-op. All failures are recorded
/// in the diagnostics log instead of escaping into an engine event handler.
/// The Windows Service host never uses this service (session 0 has no
/// desktop or audio session).
/// </summary>
public sealed class DesktopNotificationService
{
    private readonly ISettingsService _settings;
    private readonly AppDiagnosticsLog? _diagnostics;
    private TrayService? _tray;

    public DesktopNotificationService(ISettingsService settings, AppDiagnosticsLog? diagnostics = null)
    {
        _settings = settings;
        _diagnostics = diagnostics;
    }

    /// <summary>Wires the tray icon created by the composition root. Until
    /// this is called (or if it never is), balloon display is a no-op.</summary>
    public void AttachTray(TrayService tray) => _tray = tray;

    /// <summary>Presents one alert on the local surfaces its severity and
    /// the current settings allow. Never throws.</summary>
    public void NotifyImportant(NetworkEvent alert)
    {
        try
        {
            if (Application.Current is null) return; // headless / no desktop session
            var notifications = _settings.Current.Notifications;
            if (DesktopNotificationGate.ShouldShowDesktopNotification(notifications, alert.Severity)
                && _tray is not null)
            {
                var title = string.Format(CultureInfo.CurrentCulture,
                    LocalizationService.Get("Str.Desktop.AlertTitle", "Network Diagnostic alert — {0}"),
                    alert.Severity.ToString());
                _tray.ShowBalloon(title, alert.Message);
            }
            if (DesktopNotificationGate.ShouldPlaySound(notifications, alert.Severity))
            {
                if (alert.Severity == EventSeverity.Critical) SystemSounds.Hand.Play();
                else SystemSounds.Exclamation.Play();
            }
        }
        catch (Exception ex)
        {
            try
            {
                _diagnostics?.Add(DiagnosticsCategories.Notifications,
                    $"Desktop notification failed: {ex.GetType().Name}: {ex.Message}");
            }
            catch { /* diagnostics must never break alerting */ }
        }
    }
}
