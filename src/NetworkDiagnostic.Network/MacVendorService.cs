namespace NetworkDiagnostic.Network;

/// <summary>Vendor information for a MAC address prefix (OUI).</summary>
public sealed record MacVendorInfo(string MacAddress, string Oui, string? Vendor, string Source);

/// <summary>
/// Offline MAC-vendor (OUI) lookup for the most common manufacturers, plus a normalized
/// MAC formatter. Deliberately local: no network dependency, deterministic results.
/// Unknown OUIs return "Unknown vendor" — never a fabricated name.
/// </summary>
public static class MacVendorService
{
    private static readonly Dictionary<string, string> Oui = new(StringComparer.OrdinalIgnoreCase)
    {
        // Virtualization
        ["000C29"] = "VMware, Inc.", ["005056"] = "VMware, Inc.", ["000569"] = "VMware, Inc.",
        ["00163E"] = "Xen source", ["080027"] = "VirtualBox (PCS Systemtechnik)", ["0A0027"] = "VirtualBox (PCS Systemtechnik)",
        ["00155D"] = "Microsoft Hyper-V", ["0050F2"] = "Microsoft Corporation", ["001C42"] = "Parallels, Inc.",
        ["001CC0"] = "Parallels, Inc.", ["001C14"] = "Parallels, Inc.", ["525400"] = "QEMU/KVM virtual NIC",

        // Phones / tablets / consumer
        ["001A11"] = "Google, Inc.", ["3C5AB4"] = "Google, Inc.", ["F4F5D8"] = "Google, Inc.",

        // Phones / tablets / consumer

        // Router / AP makers
        ["00000C"] = "Cisco Systems", ["0001C7"] = "Cisco Systems", ["000532"] = "Cisco Systems",
        ["000A41"] = "Cisco Systems", ["0019AA"] = "Cisco Systems", ["000B46"] = "Cisco Systems",
        ["000E38"] = "Cisco Systems", ["001209"] = "Cisco Systems", ["00156D"] = "Cisco Systems",
        ["001DA1"] = "Cisco Systems", ["00605D"] = "Cisco Systems",
        ["00227D"] = "Cisco-Linksys", ["0007EB"] = "Cisco-Linksys", ["001217"] = "Cisco-Linksys",
        ["586D8F"] = "Cisco-Linksys", ["00045A"] = "Belkin International", ["001150"] = "Belkin International",
        ["000FB5"] = "Netgear", ["0026F2"] = "Netgear", ["B0B98A"] = "Netgear", ["001E2A"] = "Netgear",
        ["0050BA"] = "D-Link", ["0015E9"] = "D-Link", ["0080C8"] = "D-Link", ["0050F1"] = "TP-Link Technologies",
        ["50C7BF"] = "TP-Link Technologies", ["AC84C6"] = "TP-Link Technologies", ["64CC2E"] = "TP-Link Technologies",
        ["00118F"] = "Accton Technology", ["00904B"] = "OvisLink (AirLive)", ["0030BD"] = "Gemtek Technology",
        ["788A20"] = "Ubiquiti Networks", ["44D9E7"] = "Ubiquiti Networks", ["F09FC2"] = "Ubiquiti Networks",
        ["24A43C"] = "Ubiquiti Networks", ["DC9FDB"] = "Ubiquiti Networks",

        // Phones / tablets / consumer
        ["00252D"] = "Apple, Inc.", ["0026B0"] = "Apple, Inc.", ["0026BB"] = "Apple, Inc.",
        ["002481"] = "Apple, Inc.", ["0017F2"] = "Apple, Inc.", ["002332"] = "Apple, Inc.",
        ["002500"] = "Apple, Inc.", ["001EC2"] = "Apple, Inc.", ["F01898"] = "Apple, Inc.",
        ["AC87A3"] = "Apple, Inc.", ["A4D18C"] = "Apple, Inc.", ["D850E6"] = "Apple, Inc.",
        ["001DD9"] = "Samsung Electro-Mechanics", ["002490"] = "Samsung Electronics", ["5CC9D3"] = "Samsung Electronics",
        ["04CF6C"] = "LG Electronics", ["0018E7"] = "LG Electronics", ["CCFA00"] = "LG Electronics",
        ["84A134"] = "Xiaomi Communications", ["0C1DAF"] = "Xiaomi Communications", ["FCE3BC"] = "Xiaomi Communications",

        // PC makers
        ["0021CC"] = "Hewlett Packard", ["00264E"] = "Hewlett Packard", ["00269E"] = "Hewlett-Packard",
        ["3CD92B"] = "Hewlett Packard", ["D48564"] = "Hewlett Packard", ["001E0B"] = "Hewlett Packard",
        ["000D87"] = "Hewlett Packard",
        ["0021A0"] = "Dell Inc.", ["00237E"] = "Dell Inc.", ["00188B"] = "Dell Inc.",
        ["F04DA2"] = "Dell Inc.", ["B8CA3A"] = "Dell Inc.", ["001D92"] = "Dell Inc.",
        ["002354"] = "Lenovo (Beijing)", ["5CF9DD"] = "Lenovo", ["54EE75"] = "Lenovo Mobile",
        ["F0CB51"] = "Wistron Corporation", ["001F5B"] = "Wistron Corporation", ["5083BF"] = "Wistron InfoComm",
        ["A0A8CD"] = "Wistron InfoComm", ["E8B748"] = "Elitegroup Computer Systems",

        // NIC / chip vendors
        ["001B21"] = "Intel Corporation", ["0024D7"] = "Intel Corporate", ["00E04C"] = "Realtek Semiconductor",
        ["0090F5"] = "Advanced Micro Devices", ["0002B3"] = "Intel Corporation", ["00A0C9"] = "Intel Corporation",
        ["00AA00"] = "Intel Corporation", ["00D0B7"] = "Intel Corporation", ["001F33"] = "Intel Corporate",
        ["001F3B"] = "Intel Corporate", ["001FC2"] = "Intel Corporate", ["001E64"] = "Intel Corporate",
        ["001E65"] = "Intel Corporate", ["002314"] = "Intel Corporate",
        ["00241C"] = "Fibocom Wireless", ["003AE9"] = "AzureWave Technology", ["00266F"] = "AzureWave Technology",
        ["001132"] = "Cameo Communications", ["0010E0"] = "SMC Networks",
        ["004005"] = "Cabletron Systems", ["0080AD"] = "American Megatrends", ["000102"] = "3Com",
        ["00104B"] = "3Com", ["005004"] = "US Robotics", ["00195F"] = "HON HAI Precision (Foxconn)",
    };

    /// <summary>Normalizes a MAC address to "AA:BB:CC:DD:EE:FF"; returns null when invalid.</summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var hex = new string(input.Where(char.IsLetterOrDigit).ToArray());
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit)) return null;
        return string.Join(':', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2).ToUpperInvariant()));
    }

    /// <summary>Looks up the vendor of the first three octets. Offline, deterministic.</summary>
    public static MacVendorInfo Lookup(string? macAddress)
    {
        var normalized = Normalize(macAddress);
        if (normalized is null)
            return new MacVendorInfo(macAddress ?? "", "", null, "Invalid MAC address.");
        var oui = normalized.Replace(":", "")[..6];
        return Oui.TryGetValue(oui, out var vendor)
            ? new MacVendorInfo(normalized, oui, vendor, "Offline OUI table")
            : new MacVendorInfo(normalized, oui, null, "Unknown vendor (not in the offline OUI table).");
    }
}
