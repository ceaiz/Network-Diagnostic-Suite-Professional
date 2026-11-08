namespace NetworkDiagnostic.Network;

/// <summary>
/// Small, curated IEEE OUI (first three MAC octets) → vendor table.
/// Only prefixes that are widely documented are included; an unknown vendor returns
/// null and the UI simply shows no vendor — vendors are never guessed.
/// </summary>
public static class OuiVendorLookup
{
    private static readonly Dictionary<string, string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["000C29"] = "VMware", ["000569"] = "VMware", ["005056"] = "VMware",
        ["080027"] = "VirtualBox", ["525400"] = "QEMU/KVM", ["00155D"] = "Microsoft Hyper-V",
        ["00E04C"] = "Realtek",
        ["B827EB"] = "Raspberry Pi", ["DCA632"] = "Raspberry Pi",
        ["5CCF7F"] = "Espressif", ["240AC4"] = "Espressif", ["30AEA4"] = "Espressif",
        ["000393"] = "Apple", ["000502"] = "Apple", ["000D93"] = "Apple",
        ["0010FA"] = "Apple", ["001B63"] = "Apple", ["0016CB"] = "Apple",
        ["001632"] = "Samsung", ["001882"] = "Huawei", ["00259E"] = "Huawei",
        ["001422"] = "Dell", ["001B21"] = "Intel"
    };

    /// <summary>Maps a MAC address (any separator style) to its vendor, or null when unknown.</summary>
    public static string? Lookup(string? macAddress)
    {
        if (string.IsNullOrWhiteSpace(macAddress)) return null;
        var hex = macAddress.Replace(":", "").Replace("-", "").Replace(".", "").Trim();
        return hex.Length >= 6 && Vendors.TryGetValue(hex[..6], out var vendor) ? vendor : null;
    }
}
