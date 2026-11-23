using System.Text.RegularExpressions;

namespace NetworkDiagnostic.Network;

/// <summary>A nearby Wi-Fi network observed during the survey.</summary>
public sealed record WiFiSurveyNetwork(
    string Ssid, string Bssid, int? Channel, string Band, int? SignalPercent, string Frequency, string? Authentication);

/// <summary>
/// Wi-Fi environment survey via <c>netsh wlan show networks mode=bssid</c>: lists nearby
/// access points with channel, band and signal strength. Read-only, Windows-only;
/// on other platforms or without a wireless adapter it returns an empty list.
/// </summary>
public sealed class WiFiSurveyService
{
    public static IReadOnlyList<WiFiSurveyNetwork> Survey()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var run = CommandLineRunner.Run("netsh.exe", "wlan show networks mode=bssid", 6000);
        if (run.TimedOut || string.IsNullOrWhiteSpace(run.Output)) return [];
        return Parse(run.Output);
    }

    public static IReadOnlyList<WiFiSurveyNetwork> Parse(string netshOutput)
    {
        // netsh layout: "SSID n : value" then indented "Authentication", "BSSID k : mac",
        // then per-BSSID "Signal", "Channel", "Radio type". Walk sequentially and attach
        // signal/channel to the most recent BSSID.
        var networks = new List<WiFiSurveyNetwork>();
        string? ssid = null;
        string? auth = null;
        string? bssid = null;
        int? signal = null, channel = null;
        string? radio = null;

        void Flush()
        {
            if (ssid is null || bssid is null) return;
            networks.Add(new WiFiSurveyNetwork(ssid, bssid, channel, BandOf(channel, radio), signal,
                channel is null ? "?" : NetworkInventoryService.ChannelToFrequency(channel.Value), auth));
        }

        foreach (var rawLine in netshOutput.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();

            if (key.StartsWith("SSID", StringComparison.Ordinal) && !key.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                ssid = value.Length == 0 ? "(hidden network)" : value;
                bssid = null; signal = null; channel = null; radio = null;
                continue;
            }
            if (key.Equals("Authentication", StringComparison.OrdinalIgnoreCase)) { auth = value; continue; }
            if (key.Equals("Encryption", StringComparison.OrdinalIgnoreCase)) { continue; }
            if (key.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                bssid = value;
                signal = null; channel = null; radio = null;
                continue;
            }
            if (key.Equals("Signal", StringComparison.OrdinalIgnoreCase))
            {
                var percent = Regex.Match(value, @"\d+");
                signal = percent.Success ? int.Parse(percent.Value, System.Globalization.CultureInfo.InvariantCulture) : null;
                continue;
            }
            if (key.Equals("Channel", StringComparison.OrdinalIgnoreCase))
            {
                channel = int.TryParse(value.Split(' ')[0], out var ch) ? ch : null;
                continue;
            }
            if (key.StartsWith("Radio type", StringComparison.OrdinalIgnoreCase)) { radio = value; continue; }
        }
        Flush();
        return networks;
    }

    private static string BandOf(int? channel, string? radio)
    {
        if (channel is >= 1 and <= 14) return "2.4 GHz";
        if (channel is >= 32) return channel <= 68 || channel >= 96 ? "5 GHz" : "5/6 GHz";
        if (radio is not null && radio.Contains("60GHz", StringComparison.OrdinalIgnoreCase)) return "60 GHz";
        return "?";
    }
}
