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
    public static bool IsStatusCommand(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("/status", StringComparison.OrdinalIgnoreCase)) return false;
        return trimmed.Length == 7 || trimmed[7] is ' ' or '@' or '\t';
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
    private long _offset;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    /// <param name="settings">Settings source; re-read on every poll cycle.</param>
    /// <param name="statusProvider">Builds the reply text for /status.</param>
    /// <param name="http">Injected for tests; owned when null.</param>
    public TelegramStatusService(ISettingsService settings, Func<string> statusProvider, HttpClient? http = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _statusProvider = statusProvider ?? throw new ArgumentNullException(nameof(statusProvider));
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
    }

    /// <summary>True while the polling loop is running.</summary>
    public bool IsRunning => _loop is { IsCompleted: false };

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_loop is not null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception) { /* stopping must never throw */ }
        }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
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
            catch (Exception)
            {
                // A failed poll (network down, Telegram unreachable) retries
                // quietly — the loop must survive until StopAsync.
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

        string body;
        using (var response = await _http.GetAsync(
            $"{TelegramApiBase}{token}/getUpdates?timeout=5&offset={_offset}", ct).ConfigureAwait(false))
        {
            if (!response.IsSuccessStatusCode) return 0;
            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }

        var updates = TelegramCommandParsing.ParseUpdates(body);
        var replies = 0;
        foreach (var update in updates)
        {
            _offset = Math.Max(_offset, update.UpdateId + 1);
            if (!string.Equals(update.ChatId, configuredChat, StringComparison.Ordinal))
                continue; // not our chat: never answer strangers
            if (!TelegramCommandParsing.IsStatusCommand(update.Text))
                continue;
            await ReplyAsync(token, update.ChatId, _statusProvider(), ct).ConfigureAwait(false);
            replies++;
        }
        return replies;
    }

    private async Task ReplyAsync(string botToken, string chatId, string text, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TelegramApiBase}{botToken}/sendMessage");
        var payload = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["chat_id"] = chatId,
            ["text"] = text
        });
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        // A failed reply is not retried and never surfaces: the next /status
        // from the user simply asks again.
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
