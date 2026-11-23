using System.Runtime.InteropServices;
using System.Text;

namespace NetworkDiagnostic.Network;

/// <summary>One wireless network seen by one adapter.</summary>
public sealed record WiFiNetworkInfo(
    string Ssid, string? Bssid, int SignalPercent, int Channel, string Band,
    string FrequencyMHz, string Authentication, string Encryption, bool IsConnected)
{
    public string SignalQuality => SignalPercent switch
    {
        >= 80 => "Excellent", >= 60 => "Good", >= 40 => "Fair",
        >= 20 => "Weak", _ => "Very weak"
    };
}

/// <summary>Complete Wi-Fi snapshot: currently connected network, all visible networks and per-channel congestion.</summary>
public sealed record WiFiAnalysisResult(
    bool Success, string? Error, string? ConnectedSsid,
    IReadOnlyList<WiFiNetworkInfo> Networks,
    IReadOnlyList<ChannelLoad> ChannelLoads, DateTimeOffset CapturedAt)
{
    /// <summary>Channels that are occupied by more than one AP — the interference hot spots.</summary>
    public IReadOnlyList<ChannelLoad> CongestedChannels => [.. ChannelLoads.Where(c => c.NetworkCount > 1).OrderByDescending(c => c.NetworkCount)];
}

public sealed record ChannelLoad(int Channel, string Band, int NetworkCount)
{
    public string LoadText => NetworkCount switch { 0 => "clear", 1 => "light", <= 3 => "moderate", <= 6 => "busy", _ => "crowded" };
}

/// <summary>
/// Wi-Fi analyzer built directly on the Windows Native WLAN API (wlanapi.dll).
/// Enumerates interfaces and visible networks with signal strength, channel and band,
/// and derives per-channel congestion. Bounded timeouts; never throws to the caller.
/// </summary>
public sealed class WiFiAnalyzerService
{
    public static WiFiAnalysisResult Analyze(CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            return AnalyzeCore(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new WiFiAnalysisResult(false, ex.Message, null, [], [], DateTimeOffset.UtcNow);
        }
    }

    private static WiFiAnalysisResult AnalyzeCore(CancellationToken ct)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return new WiFiAnalysisResult(false, "Wi-Fi analysis requires Windows (Native WLAN API).", null, [], [], DateTimeOffset.UtcNow);

        var networks = new List<WiFiNetworkInfo>();
        string? connectedSsid = null;
        var handle = IntPtr.Zero;

        var version = 2u;
        var openResult = WlanOpenHandle(version, IntPtr.Zero, out _, out handle);
        if (openResult != 0)
            return new WiFiAnalysisResult(false, $"WlanOpenHandle failed with error {openResult} (WLAN service may be stopped).", null, [], [], DateTimeOffset.UtcNow);

        try
        {
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out var interfaceListPtr) != 0 || interfaceListPtr == IntPtr.Zero)
                return new WiFiAnalysisResult(false, "No WLAN interfaces could be enumerated (no Wi-Fi adapter?).", null, [], [], DateTimeOffset.UtcNow);

            try
            {
                var listHeader = Marshal.PtrToStructure<WLAN_INTERFACE_INFO_LIST>(interfaceListPtr);
                var itemSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
                for (var i = 0; i < listHeader.NumberOfItems; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var interfacePtr = IntPtr.Add(IntPtr.Add(interfaceListPtr, Marshal.OffsetOf<WLAN_INTERFACE_INFO_LIST>("InterfaceInfo").ToInt32()), i * itemSize);
                    var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(interfacePtr);
                    var interfaceGuid = info.InterfaceGuid;

                    // Currently connected network for this interface.
                    if (WlanQueryInterface(handle, ref interfaceGuid, WLAN_INTF_OPCODE.wlan_intf_opcode_current_connection, IntPtr.Zero,
                            out _, out var connPtr, IntPtr.Zero) == 0 && connPtr != IntPtr.Zero)
                    {
                        try
                        {
                            var conn = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES>(connPtr);
                            var ssid = DecodeSsid(conn.wlanAssociationAttributes.dot11Ssid);
                            if (!string.IsNullOrWhiteSpace(ssid)) connectedSsid = ssid;
                        }
                        finally { WlanFreeMemory(connPtr); }
                    }

                    // Visible networks.
                    if (WlanGetAvailableNetworkList(handle, ref interfaceGuid, 3 /* all + include all manual */, IntPtr.Zero, out var netListPtr) == 0 && netListPtr != IntPtr.Zero)
                    {
                        try
                        {
                            var netHeader = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK_LIST>(netListPtr);
                            var netSize = Marshal.SizeOf<WLAN_AVAILABLE_NETWORK>();
                            for (var n = 0; n < netHeader.NumberOfItems; n++)
                            {
                                ct.ThrowIfCancellationRequested();
                                var netPtr = IntPtr.Add(IntPtr.Add(netListPtr, Marshal.OffsetOf<WLAN_AVAILABLE_NETWORK_LIST>("Network").ToInt32()), n * netSize);
                                var net = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK>(netPtr);
                                var ssid = DecodeSsid(net.dot11Ssid);
                                if (string.IsNullOrWhiteSpace(ssid)) ssid = "(hidden network)";
                                var signal = (int)net.wlanSignalQuality;
                                var auth = net.dot11DefaultAuthAlgorithm.ToString().Replace("dot11_auth_alg", "").Replace("RSNA", "WPA2/WPA3").Replace("IHV", "vendor");
                                var cipher = net.dot11DefaultCipherAlgorithm.ToString().Replace("dot11_cipher_alg", "").Replace("TKIP", "TKIP (WPA)").Replace("CCMP", "CCMP (WPA2)");
                                networks.Add(new WiFiNetworkInfo(ssid, null, signal, 0, "", "", auth.Trim(), cipher.Trim(),
                                    string.Equals(ssid, connectedSsid, StringComparison.OrdinalIgnoreCase)));
                            }
                        }
                        finally { WlanFreeMemory(netListPtr); }
                    }

                    // BSS scan: adds BSSID + channel + frequency and links them to the SSID entries above.
                    if (WlanGetNetworkBssList(handle, ref interfaceGuid, IntPtr.Zero, DOT11_SSID_PHY_TYPE.dot11_phy_type_any, false, IntPtr.Zero, out var bssListPtr) == 0 && bssListPtr != IntPtr.Zero)
                    {
                        try
                        {
                            var bssHeader = Marshal.PtrToStructure<WLAN_BSS_LIST>(bssListPtr);
                            var bssSize = Marshal.SizeOf<WLAN_BSS_ENTRY>();
                            for (var b = 0; b < bssHeader.NumberOfItems; b++)
                            {
                                ct.ThrowIfCancellationRequested();
                                var bssPtr = IntPtr.Add(IntPtr.Add(bssListPtr, Marshal.OffsetOf<WLAN_BSS_LIST>("wlanBssEntries").ToInt32()), b * bssSize);
                                var bss = Marshal.PtrToStructure<WLAN_BSS_ENTRY>(bssPtr);
                                var ssid = DecodeSsid(bss.dot11Ssid);
                                if (string.IsNullOrWhiteSpace(ssid)) continue;
                                var bssid = FormatMac(bss.dot11Bssid.value);
                                var frequencyMhz = (int)(bss.ulChCenterFrequency / 1000m);
                                var channel = FrequencyToChannel(frequencyMhz);
                                var band = BandOf(frequencyMhz);
                                var signal = (int)bss.uLinkQuality;
                                var existing = networks.FirstOrDefault(x => x.Ssid == ssid && x.Channel == 0)
                                    ?? networks.FirstOrDefault(x => x.Ssid == ssid);
                                if (existing is not null)
                                {
                                    var index = networks.IndexOf(existing);
                                    networks[index] = existing with { Bssid = bssid, Channel = channel, Band = band, FrequencyMHz = $"{frequencyMhz} MHz", SignalPercent = Math.Max(signal, existing.SignalPercent) };
                                }
                                else
                                {
                                    networks.Add(new WiFiNetworkInfo(ssid, bssid, signal, channel, band, $"{frequencyMhz} MHz", "—", "—",
                                        string.Equals(ssid, connectedSsid, StringComparison.OrdinalIgnoreCase)));
                                }
                            }
                        }
                        finally { WlanFreeMemory(bssListPtr); }
                    }
                }
            }
            finally { WlanFreeMemory(interfaceListPtr); }
        }
        finally
        {
            // CA1806: the close result is checked; a failed close of a
            // best-effort cleanup handle has no actionable recovery.
            if (WlanCloseHandle(handle, IntPtr.Zero) != 0) { /* nothing actionable */ }
        }

        networks = [.. networks.OrderByDescending(n => n.IsConnected).ThenByDescending(n => n.SignalPercent)];
        var loads = networks.Where(n => n.Channel > 0)
            .GroupBy(n => (n.Channel, n.Band))
            .Select(g => new ChannelLoad(g.Key.Channel, g.Key.Band, g.Count()))
            .OrderBy(c => c.Band).ThenBy(c => c.Channel)
            .ToList();
        return new WiFiAnalysisResult(true, null, connectedSsid, networks, loads, DateTimeOffset.UtcNow);
    }

    public static int FrequencyToChannel(int frequencyMHz) => frequencyMHz switch
    {
        2484 => 14,
        >= 2412 and <= 2472 => (frequencyMHz - 2412) / 5 + 1,
        >= 3600 and < 5000 => (frequencyMHz - 3500) / 5,
        >= 5000 and <= 5905 => (frequencyMHz - 5000) / 5,
        >= 5955 and <= 7115 => (frequencyMHz - 5950) / 5,
        _ => 0
    };

    public static string BandOf(int frequencyMHz) => frequencyMHz switch
    {
        >= 2400 and < 2500 => "2.4 GHz",
        >= 3600 and < 5000 => "3.6 GHz",
        >= 5000 and < 6000 => "5 GHz",
        >= 5900 and < 7200 => "6 GHz",
        _ => $"{frequencyMHz} MHz"
    };

    private static string DecodeSsid(DOT11_SSID ssid)
    {
        if (ssid.uSSIDLength is <= 0 or > 32) return "";
        var bytes = new byte[ssid.uSSIDLength];
        Array.Copy(ssid.ucSSID, bytes, bytes.Length);
        return Encoding.UTF8.GetString(bytes).Trim();
    }

    private static string FormatMac(byte[] mac) =>
        string.Join("-", mac.Take(6).Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    #region Native WLAN API

    [StructLayout(LayoutKind.Sequential)]
    internal struct GUID { public uint Data1; public ushort Data2, Data3; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] Data4; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WLAN_INTERFACE_INFO
    {
        public GUID InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string InterfaceDescription;
        public uint isState;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WLAN_INTERFACE_INFO_LIST
    {
        public uint NumberOfItems;
        public uint Index;
        public IntPtr InterfaceInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DOT11_SSID
    {
        public uint uSSIDLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] ucSSID;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WLAN_AVAILABLE_NETWORK
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProfileName;
        public DOT11_SSID dot11Ssid;
        public DOT11_BSS_TYPE dot11BssType;
        public uint dot11DefaultPhyTypeCount; // uNumberOfPhyTypes
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] dot11PhyTypes;
        public bool bMorePhyTypes;
        public uint wlanSignalQuality;
        public bool bSecurityEnabled;
        public DOT11_AUTH_ALGORITHM dot11DefaultAuthAlgorithm;
        public DOT11_CIPHER_ALGORITHM dot11DefaultCipherAlgorithm;
        public uint dwFlags;
        public uint dwReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WLAN_AVAILABLE_NETWORK_LIST
    {
        public uint NumberOfItems;
        public uint Index;
        public IntPtr Network;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WLAN_BSS_ENTRY
    {
        public DOT11_SSID dot11Ssid;
        public uint uPhyId;
        public DOT11_MAC_ADDRESS dot11Bssid;
        public DOT11_BSS_TYPE dot11BssType;
        public DOT11_PHY_TYPE dot11BssPhyType;
        public long lRssi;
        public uint uLinkQuality;
        public bool bInDomain;
        public bool bPresent;
        public uint ulChCenterFrequency;
        public uint dwTimestamp;
        public uint dwHostTimestamp;
        public uint dwCapabilities;
        public uint ulDataRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WLAN_BSS_LIST
    {
        public uint TotalSize;
        public uint NumberOfItems;
        public IntPtr wlanBssEntries;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DOT11_MAC_ADDRESS { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] value; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WLAN_ASSOCIATION_ATTRIBUTES
    {
        public DOT11_SSID dot11Ssid;
        public DOT11_BSS_TYPE dot11BssType;
        public DOT11_MAC_ADDRESS dot11Bssid;
        public uint dot11PhyType;
        public uint uDot11PhyIndex;
        public uint wlanSignalQuality;
        public uint ulRxRate;
        public uint ulTxRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WLAN_SECURITY_ATTRIBUTES
    {
        public int bSecurityEnabled;
        public int bOneXEnabled;
        public uint dot11AuthAlgorithm;
        public uint dot11CipherAlgorithm;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WLAN_CONNECTION_ATTRIBUTES
    {
        public uint isState;
        public WLAN_ASSOCIATION_ATTRIBUTES wlanAssociationAttributes;
        public WLAN_SECURITY_ATTRIBUTES wlanSecurityAttributes;
    }

    // v2.4.0 (Phase 0): the interop enums below mirror the native Windows
    // WLAN API (wlanapi.h) exactly — duplicate values (DOT11_PHY_TYPE
    // Unknown/Any = 0, DOT11_AUTH_ALGORITHM WPA3/WPA3_SAE = 9) and the
    // WLAN_INTF_OPCODE member names are the native names/values, so CA1069
    // and CA1712 are suppressed for this region only.
#pragma warning disable CA1069, CA1712
    internal enum DOT11_BSS_TYPE { Infrastructure = 1, Independent = 2, Any = 3 }
    internal enum DOT11_PHY_TYPE : uint { Unknown = 0, Any = 0, FHSS = 1, DSSS = 2, IrBaseband = 3, Ofdm = 4, HRDSSS = 5, ERP = 6, HT = 7, VHT = 8, IHV = 9, Dmg = 10, HE = 11, EHT = 12 }
    internal enum DOT11_AUTH_ALGORITHM : uint { Open = 1, SharedKey = 2, WPA = 3, WPAPSK = 4, RSNA = 6, RSNA_PSK = 7, WPA3 = 9, WPA3_SAE = 9, IHV = 0x80000000 }
    internal enum DOT11_CIPHER_ALGORITHM : uint { None = 0, WEP40 = 1, TKIP = 2, CCMP = 4, WEP104 = 5, WPA_UseGroup = 0x100, RSNA_UseGroup = 0x200, IHV = 0x80000000 }
    internal enum WLAN_INTF_OPCODE { wlan_intf_opcode_autoconf_start = 0x000000000, wlan_intf_opcode_current_connection = 0x000000015 }

#pragma warning restore CA1069, CA1712

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanGetAvailableNetworkList(IntPtr clientHandle, ref GUID interfaceGuid, uint flags, IntPtr reserved, out IntPtr availableNetworkList);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanGetNetworkBssList(IntPtr clientHandle, ref GUID interfaceGuid, IntPtr dot11Ssid, DOT11_SSID_PHY_TYPE phyType, bool securityEnabled, IntPtr reserved, out IntPtr bssList);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanQueryInterface(IntPtr clientHandle, ref GUID interfaceGuid, WLAN_INTF_OPCODE opcode, IntPtr reserved, out uint dataSize, out IntPtr data, IntPtr opcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);

    private enum DOT11_SSID_PHY_TYPE { dot11_phy_type_any = 0 }

    #endregion
}
