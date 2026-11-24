namespace NetworkDiagnostic.Network;

/// <summary>
/// The Traffic Inspector's packet-list filter predicate (v2.5.0 Phase 2):
/// by attributed process name, by protocol, and by a free-text substring of
/// the source/destination address. Pure and allocation-free per packet, so
/// the view model can run it over a buffer snapshot on every refresh tick.
/// A null/blank criterion matches everything.
/// </summary>
public static class PacketListFilter
{
    /// <summary>Returns true when <paramref name="packet"/> passes every active criterion.</summary>
    /// <param name="packet">The decoded packet.</param>
    /// <param name="processName">The packet's attributed process name (may be null).</param>
    /// <param name="protocol">Protocol to keep, or null for all protocols.</param>
    /// <param name="processFilter">Process name to keep (case-insensitive exact match), or null/blank for all.</param>
    /// <param name="addressText">Substring to find in the source or destination address, or null/blank for all.</param>
    public static bool Matches(
        DecodedPacket packet,
        string? processName,
        TrafficProtocol? protocol,
        string? processFilter,
        string? addressText)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (protocol is { } wanted && packet.Protocol != wanted) return false;
        if (!string.IsNullOrWhiteSpace(processFilter))
        {
            if (processName is null) return false;
            if (!string.Equals(processName, processFilter.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        }
        if (!string.IsNullOrWhiteSpace(addressText))
        {
            var needle = addressText.Trim();
            if (!packet.SourceAddress.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                !packet.DestinationAddress.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>True when at least one criterion is active.</summary>
    public static bool AnyActive(TrafficProtocol? protocol, string? processFilter, string? addressText) =>
        protocol is not null || !string.IsNullOrWhiteSpace(processFilter) || !string.IsNullOrWhiteSpace(addressText);
}
