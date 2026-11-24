using System.Text;
using System.Text.Json;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Core.Options;

namespace NetworkDiagnostic.Core.Services;

/// <summary>One inbound Telegram bot update reduced to what command handling needs.</summary>
public sealed record TelegramUpdate(long UpdateId, string ChatId, string Text);

/// <summary>Pure helpers for the two-way Telegram feature (v2.1.0).</summary>
public static class TelegramCommandParsing
{
    /// <summary>
    /// True for a /status command: "/status", "/status@BotName" or
    /// "/status anything" (case-insensitive). Anything else is not a command
    /// this app answers.
    /// </summary>
    public static bool IsStatusCommand(string? text) => IsCommand(text, "/status");
    public static bool IsTargetsCommand(string? text) => IsCommand(text, "/targets");
    public static bool IsReportCommand(string? text) => IsCommand(text, "/report");

    private static bool IsCommand(string? text, string command)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (!trimmed.StartsWith(command, StringComparison.OrdinalIgnoreCase)) return false;
        return trimmed.Length == command.Length || trimmed[command.Length] is ' ' or '@' or '\t';
    }

    /// <summary>
    /// Parses a getUpdates response body into the message updates it carries.
    /// Malformed JSON and non-message updates yield an empty list — a bad
    /// payload must never crash the polling loop.
    /// </summary>
    public static IReadOnlyList<TelegramUpdate> ParseUpdates(string? json)
    {
        var updates = new List<TelegramUpdate>();
        if (string.IsNullOrWhiteSpace(json)) return updates;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var result)
                || result.ValueKind != JsonValueKind.Array)
                return updates;
            foreach (var item in result.EnumerateArray())
            {
                if (!item.TryGetProperty("update_id", out var idElement) || !idElement.TryGetInt64(out var updateId))
                    continue;
                if (!item.TryGetProperty("message", out var message)
                    || !message.TryGetProperty("chat", out var chat)
                    || !chat.TryGetProperty("id", out var chatId))
                    continue;
                var text = message.TryGetProperty("text", out var textElement) ? textElement.GetString() ?? string.Empty : string.Empty;
                updates.Add(new TelegramUpdate(updateId, chatId.ToString(), text));
            }
        }
        catch (JsonException)
        {
            return [];
        }
        return updates;
    }
}

/// <summary>
/// Two-way Telegram (v2.1.0): polls the configured bot with getUpdates and
/// answers a /status command — sent from the configured chat only — with a
/// status text supplied by the host (monitoring state + target summary).
/// Any other chat, and any other text, is ignored: the bot never leaks the
/// network status to strangers who happen to message it.
///
/// Fault discipline mirrors <see cref="NotificationService"/>: polling and
/// replying never throw into the host, the bot token (part of the API URL)
/// is never written to an error string, and the update offset is kept in
/// memory only — after an app restart, already-answered commands can be
/// re-delivered by Telegram once, which is harmless (the reply is a status
/// snapshot, and the offset advances past them again immediately).
/// </summary>
public sealed class TelegramStatusService : IDisposable
{
    private const string TelegramApiBase = "https://api.telegram.org/bot";

    private readonly ISettingsService _settings;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<string> _statusProvider;
    private readonly Func<string>? _targetsProvider;
    private readonly Func<string>? _reportProvider;
    private readonly AppDiagnosticsLog? _diagnostics;
    private long _offset;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public string? LastError { get; private set; }
    public DateTimeOffset? LastPollUtc { get; private set; }

    /// <param name="settings">Settings source; re-read on every poll cycle.</param>
    /// <param name="statusProvider">Builds the reply text for /status.</param>
    /// <param name="http">Injected for tests; owned when null. Kept as the third
    /// parameter so existing call sites (positional and named) keep compiling;
    /// the v2.2.0 providers/diagnostics are optional parameters after it.</param>
    public TelegramStatusService(ISettingsService settings, Func<string> statusProvider, HttpClient? http = null,
        Func<string>? targetsProvider = null, Func<string>? reportProvider = null, AppDiagnosticsLog? diagnostics = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _statusProvider = statusProvider ?? throw new ArgumentNullException(nameof(statusProvider));
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        _targetsProvider = targetsProvider;
        _reportProvider = reportProvider;
        _diagnostics = diagnostics;
    }

    /// <summary>True while the polling loop is running.</summary>
    public bool IsRunning => _loop is { IsCompleted: false };

    private readonly object _startStopSync = new();

    public void Start()
    {
        // v2.5 audit fix: Start used to be a check-then-create with no lock —
        // the service Worker calls it from both its main loop and the
        // settings-changed handler, so two near-simultaneous calls could
        // start two polling loops (the first CTS overwritten, uncancellable,
        // both loops mutating _offset). Guard start/stop with one lock.
        lock (_startStopSync)
        {
            if (IsRunning) return;
            // v2.2.0: clear any webhook that would make getUpdates fail with 409.
            // Fire-and-forget: failure is recorded in LastError/diagnostics, never thrown.
            _ = DeleteWebhookOnStartAsync();
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoopAsync(_cts.Token));
        }
    }

    private async Task DeleteWebhookOnStartAsync()
    {
        try
        {
            var n = CurrentNotifications();
            if (!n.TelegramEnabled || string.IsNullOrWhiteSpace(n.TelegramBotToken)) return;
            await DeleteWebhookAsync(n.TelegramBotToken.Trim(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception) { /* recorded inside DeleteWebhookAsync where possible */ }
    }

    private async Task<bool> DeleteWebhookAsync(string token, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{TelegramApiBase}{token}/deleteWebhook");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LastError = $"deleteWebhook failed with HTTP {(int)response.StatusCode}.";
                _diagnostics?.Add(DiagnosticsCategories.Telegram, LastError);
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = $"deleteWebhook failed: {ex.GetType().Name}.";
            _diagnostics?.Add(DiagnosticsCategories.Telegram, LastError);
            return false;
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (_startStopSync)
        {
            cts = _cts;
            loop = _loop;
            _cts = null;
            _loop = null;
        }
        cts?.Cancel();
        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception) { /* stopping must never throw */ }
        }
        cts?.Dispose();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(ct);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // A failed poll retries — the loop must survive until
                // StopAsync — but it is no longer silent (v2.3.0, Task 3):
                // PollOnceAsync records its own expected failures, so anything
                // reaching here is unexpected and is recorded the same way
                // (type name only; the bot token is part of the API URL).
                LastError = $"Telegram polling loop failed: {ex.GetType().Name}.";
                try { _diagnostics?.Add(DiagnosticsCategories.Telegram, LastError); }
                catch { /* diagnostics must never break polling */ }
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>
    /// One getUpdates round: fetches pending updates, advances the offset
    /// past every one of them, and replies to each /status command from the
    /// configured chat. Returns how many replies were sent. Never throws
    /// (except caller cancellation).
    /// </summary>
    public async Task<int> PollOnceAsync(CancellationToken ct = default)
    {
        var notifications = CurrentNotifications();
        if (!notifications.TelegramEnabled
            || string.IsNullOrWhiteSpace(notifications.TelegramBotToken)
            || string.IsNullOrWhiteSpace(notifications.TelegramChatId))
            return 0;

        var token = notifications.TelegramBotToken.Trim();
        var configuredChat = notifications.TelegramChatId.Trim();
        LastPollUtc = DateTimeOffset.UtcNow;

        string body;
        try
        {
            using var response = await _http.GetAsync(
                $"{TelegramApiBase}{token}/getUpdates?timeout=5&offset={_offset}", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                if (status == 409)
                {
                    // Webhook / another poller conflict: try to clear the webhook once.
                    var cleared = await DeleteWebhookAsync(token, ct).ConfigureAwait(false);
                    LastError = $"getUpdates failed with HTTP 409 (Conflict): a webhook or another poller is active for this bot; deleteWebhook was called to resolve the conflict (succeeded: {cleared}).";
                }
                else
                {
                    LastError = $"getUpdates failed with HTTP {status}.";
                }
                _diagnostics?.Add(DiagnosticsCategories.Telegram, LastError);
                return 0;
            }
            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LastError = $"getUpdates failed: {ex.GetType().Name}.";
            _diagnostics?.Add(DiagnosticsCategories.Telegram, LastError);
            return 0;
        }

        var updates = TelegramCommandParsing.ParseUpdates(body);
        var replies = 0;
        foreach (var update in updates)
        {
            if (!string.Equals(update.ChatId, configuredChat, StringComparison.Ordinal))
            {
                _offset = Math.Max(_offset, update.UpdateId + 1);
                continue; // not our chat: never answer strangers
            }
            string? replyText = null;
            string? commandName = null;
            if (TelegramCommandParsing.IsStatusCommand(update.Text)) { commandName = "/status"; replyText = SafeProvider(_statusProvider); }
            else if (TelegramCommandParsing.IsTargetsCommand(update.Text)) { commandName = "/targets"; replyText = _targetsProvider is null ? "The /targets command is unavailable in this build/host." : SafeProvider(_targetsProvider); }
            else if (TelegramCommandParsing.IsReportCommand(update.Text)) { commandName = "/report"; replyText = _reportProvider is null ? "The /report command is unavailable in this build/host." : SafeProvider(_reportProvider); }

            if (replyText is null || commandName is null)
            {
                // Not a command for us: advance past it.
                _offset = Math.Max(_offset, update.UpdateId + 1);
                continue;
            }
            var ok = await ReplyAsync(token, update.ChatId, replyText, ct).ConfigureAwait(false);
            if (!ok)
            {
                // Do NOT advance the offset: this update will be retried on the next poll.
                LastError = $"Reply to {commandName} failed (sendMessage did not succeed).";
                _diagnostics?.Add(DiagnosticsCategories.Telegram, LastError);
                break;
            }
            _offset = Math.Max(_offset, update.UpdateId + 1);
            _diagnostics?.Add(DiagnosticsCategories.Telegram, $"Answered {commandName} from the configured chat.");
            replies++;
        }
        return replies;
    }

    private string SafeProvider(Func<string> provider)
    {
        try { return provider() ?? string.Empty; }
        catch (Exception ex)
        {
            // v2.3.0 (Task 3): a throwing status/targets/report provider used
            // to degrade to the fallback text with no record anywhere.
            LastError = $"Telegram reply provider failed: {ex.GetType().Name}.";
            try { _diagnostics?.Add(DiagnosticsCategories.Telegram, LastError); }
            catch { /* diagnostics must never break polling */ }
            return "Status is unavailable right now.";
        }
    }

    private async Task<bool> ReplyAsync(string botToken, string chatId, string text, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{TelegramApiBase}{botToken}/sendMessage");
            var payload = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["chat_id"] = chatId,
                ["text"] = text
            });
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LastError = $"sendMessage failed with HTTP {(int)response.StatusCode}.";
                return false;
            }
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LastError = $"sendMessage failed: {ex.GetType().Name}.";
            return false;
        }
    }

    private NotificationSettings CurrentNotifications()
    {
        try { return _settings.Current.Notifications ?? new NotificationSettings(); }
        catch { return new NotificationSettings(); }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        if (_ownsHttp) _http.Dispose();
    }
}
