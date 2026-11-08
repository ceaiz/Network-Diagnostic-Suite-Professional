using System.Net.Sockets;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>Structured result of a WHOIS lookup.</summary>
public sealed record WhoisResult(
    string Query, string Server, bool Success, string? Registrar, string? CreationDate, string? ExpirationDate,
    IReadOnlyList<string> NameServers, string RawText, string? Error);

/// <summary>
/// WHOIS client over TCP/43. Queries IANA first, then follows the registrar referral
/// (one level) exactly like the classic whois tool. Read-only and timeout-bounded.
/// </summary>
public sealed class WhoisService
{
    public async Task<WhoisResult> QueryAsync(string domain, int timeoutMs = 8000, CancellationToken ct = default)
    {
        domain = domain.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(domain) || domain.Contains(' '))
            return new WhoisResult(domain, "", false, null, null, null, [], "", "Enter a single domain name, e.g. example.com.");

        try
        {
            var (ianaText, ianaServer) = await QueryServerAsync("whois.iana.org", domain, timeoutMs, ct);
            var referral = FindReferral(ianaText);
            if (string.IsNullOrEmpty(referral) || referral.Equals("whois.iana.org", StringComparison.OrdinalIgnoreCase))
                return Build(domain, "whois.iana.org", ianaText, null);

            var (registrarText, actualServer) = await QueryServerAsync(referral, domain, timeoutMs, ct);
            return Build(domain, actualServer, registrarText, ianaText);
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException
            or TaskCanceledException or InvalidOperationException)
        {
            return new WhoisResult(domain, "", false, null, null, null, [], "", "WHOIS lookup failed: " + ex.Message);
        }
    }

    private static WhoisResult Build(string query, string server, string text, string? ianaText)
    {
        var registrar = FindField(text, "Registrar:", "registrar:");
        var created = FindField(text, "Creation Date:", "created:", "Registered on:");
        var expires = FindField(text, "Registry Expiry Date:", "Expiration Date:", "expiry date:", "paid-till:");
        var nameServers = text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("Name Server:", StringComparison.OrdinalIgnoreCase) || l.StartsWith("nserver:", StringComparison.OrdinalIgnoreCase))
            .Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)).Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        var notFound = text.Contains("No match", StringComparison.OrdinalIgnoreCase)
            || text.Contains("NOT FOUND", StringComparison.OrdinalIgnoreCase)
            || text.Contains("No entries found", StringComparison.OrdinalIgnoreCase);
        return new WhoisResult(query, server, !notFound && text.Length > 0, registrar, created, expires,
            nameServers, text, notFound ? "No records found for this domain." : null);
    }

    private static string? FindReferral(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("refer:", StringComparison.OrdinalIgnoreCase))
                return trimmed["refer:".Length..].Trim();
            if (trimmed.StartsWith("whois:", StringComparison.OrdinalIgnoreCase))
                return trimmed["whois:".Length..].Trim();
            if (trimmed.StartsWith("Registrar WHOIS Server:", StringComparison.OrdinalIgnoreCase))
                return trimmed["Registrar WHOIS Server:".Length..].Trim();
        }
        return null;
    }

    private static string? FindField(string text, params string[] labels)
    {
        foreach (var line in text.Split('\n'))
        {
            foreach (var label in labels)
            {
                if (line.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                    return line[label.Length..].Trim();
            }
        }
        return null;
    }

    private static async Task<(string Text, string Server)> QueryServerAsync(string server, string query, int timeoutMs, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(server, 43, ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct);
        using var stream = tcp.GetStream();
        var request = Encoding.ASCII.GetBytes(query + "\r\n");
        await stream.WriteAsync(request, ct);

        var buffer = new MemoryStream();
        var chunk = new byte[8192];
        var deadline = TimeSpan.FromMilliseconds(timeoutMs);
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).AsTask().WaitAsync(deadline, ct);
            if (read == 0) break;
            buffer.Write(chunk, 0, read);
            if (buffer.Length > 512 * 1024) break; // safety bound
        }
        return (Encoding.UTF8.GetString(buffer.ToArray()), server);
    }
}
