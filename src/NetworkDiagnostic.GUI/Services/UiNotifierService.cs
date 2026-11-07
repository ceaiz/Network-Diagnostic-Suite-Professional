namespace NetworkDiagnostic.GUI.Services;

/// <summary>
/// Application-wide UI notification hub. Breaks the MainViewModel ↔ child-ViewModel
/// dependency cycle: child view models publish status/toast requests through this
/// service instead of referencing MainViewModel directly; MainViewModel subscribes
/// to the events and renders them in the shell.
/// </summary>
public interface IUiNotifier
{
    /// <summary>Raised when a component requests the shell status bar text to change.</summary>
    event Action<string>? StatusRequested;

    /// <summary>Raised when a component requests a transient toast notification.</summary>
    event Action<string, string>? ToastRequested;

    /// <summary>Requests an update of the shell status bar text.</summary>
    void SetStatus(string message);

    /// <summary>Requests a transient toast notification with the given severity
    /// ("Good", "Informational", "Warning", "Critical").</summary>
    void ShowToast(string message, string severity);
}

/// <summary>Singleton implementation of <see cref="IUiNotifier"/>. Depends on nothing
/// but itself, so it can safely be injected into both MainViewModel and child view models.</summary>
public sealed class UiNotifier : IUiNotifier
{
    public event Action<string>? StatusRequested;

    public event Action<string, string>? ToastRequested;

    public void SetStatus(string message) => StatusRequested?.Invoke(message);

    public void ShowToast(string message, string severity) => ToastRequested?.Invoke(message, severity);
}
