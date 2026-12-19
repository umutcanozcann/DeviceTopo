using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace DeviceTopo;

/// <summary>Bir aygıt için ölçülen veri akışı (bayt/sn). İlk örnekte değer yoktur.</summary>
public sealed record RateInfo(string Kind, double? InBps, double? OutBps, string Source, bool Off = false)
{
    public double Total => (InBps ?? 0) + (OutBps ?? 0);

    public string Text => Off
        ? L.T("ölçüm kapalı (araç çubuğunda \"Ağ aygıtı hızını ölç\")", "measurement off (toolbar: \"Measure network device rate\")")
        : InBps is null && OutBps is null
        ? L.T("ölçülüyor…", "measuring…")
        : Kind == "disk"
            ? L.T($"okuma {Fmt(InBps)} · yazma {Fmt(OutBps)}", $"read {Fmt(InBps)} · write {Fmt(OutBps)}")
            : L.T($"alma {Fmt(InBps)} · gönderme {Fmt(OutBps)}", $"receive {Fmt(InBps)} · send {Fmt(OutBps)}");

    public string Short => Off
        ? L.T("ölçüm kapalı", "measurement off")
        : InBps is null && OutBps is null
        ? L.T("ölçülüyor…", "measuring…")
        : $"↓ {Fmt(InBps)}  ↑ {Fmt(OutBps)}";

    public static string Fmt(double? bps)
    {
        if (bps is null) return "—";
        double v = bps.Value;
        var tr = L.Num;
        if (v >= 1e9) return (v / 1e9).ToString("0.00", tr) + " GB/s";
        if (v >= 1e6) return (v / 1e6).ToString("0.0", tr) + " MB/s";
        if (v >= 1e3) return (v / 1e3).ToString("0.0", tr) + " KB/s";
        return v.ToString("0", tr) + " B/s";
    }
}

/// <summary>
/// Windows'un gerçek sayaç sunduğu USB aygıtları için anlık veri akışı:
///  - disk: IOCTL_DISK_PERFORMANCE (birikimli okunan/yazılan bayt; disk erişim hakkı istenmeden açılır, okuma/yazma yapılmaz)
///  - ağ bağdaştırıcısı: arayüzün birikimli alınan/gönderilen baytı
/// Diğer sınıflar (HID, kamera, ses…) için Windows'ta aygıt başına sayaç yoktur; değer üretilmez.
/// </summary>
public sealed class UsbRateMeter
{
    private readonly Dictionary<string, (long A, long B, long Ticks)> _prev = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _diskPath = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, NetworkInterface>? _nics;
    private long _nicsTicks;

    /// <summary>
    /// Ağ bağdaştırıcısı istatistiği sürücüye (miniport) giden bir sorgudur; USB Wi-Fi kartında ve özellikle
    /// Wi-Fi Direct erişim noktası açıkken trafiği bozduğu bildirildi (OfflineAP, 06.12.2026). Varsayılan kapalı.
    /// Açıkken Wi-Fi Direct sanal bağdaştırıcıları hiç sorgulanmaz.
    /// </summary>
    public bool MeasureNetwork { get; set; }

    /// <summary>Anahtar: porta bağlı USB aygıtının örnek yolu.</summary>
    public Dictionary<string, RateInfo> Measure(UsbScan scan, IReadOnlyList<DeviceInfo> snap)
    {
        var result = new Dictionary<string, RateInfo>(StringComparer.OrdinalIgnoreCase);
        var children = new Dictionary<string, List<DeviceInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in snap)
        {
            if (d.ParentId is null) continue;
            if (!children.TryGetValue(d.ParentId, out var l)) children[d.ParentId] = l = new List<DeviceInfo>();
            l.Add(d);
        }

        Dictionary<string, NetworkInterface>? nics = null;
        long now = Stopwatch.GetTimestamp();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var port in scan.AllPorts)
        {
            if (port.Device is null || port.ChildHub != null) continue;
            var nodes = new List<DeviceInfo> { port.Device };
            nodes.AddRange(UsbTopology.Descendants(port.Device.Id, children));

            double inSum = 0, outSum = 0;
            bool any = false, ready = false, netOff = false;
            string? kind = null;
            var sources = new List<string>();

            foreach (var n in nodes)
            {
                (long A, long B)? counters = null;
                string? k = null;
                if (string.Equals(n.Class, "DiskDrive", StringComparison.OrdinalIgnoreCase))
                {
                    counters = ReadDisk(n.Id);
                    k = "disk";
                    if (counters != null) sources.Add($"IOCTL_DISK_PERFORMANCE ({n.Name ?? n.Id})");
                }
                else if (string.Equals(n.Class, "Net", StringComparison.OrdinalIgnoreCase))
                {
                    kind ??= "ağ";
                    if (!MeasureNetwork) { netOff = true; continue; }
                    if (n.Name != null && n.Name.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase)) continue;
                    nics ??= Nics();
                    counters = ReadNet(n.Id, nics, out string? nicName);
                    k = "ağ";
                    if (counters != null) sources.Add(L.T($"ağ arayüzü sayaçları ({nicName})", $"network interface counters ({nicName})"));
                }
                if (counters is null) continue;

                any = true;
                kind ??= k;
                seen.Add(n.Id);
                if (_prev.TryGetValue(n.Id, out var p))
                {
                    double sec = (now - p.Ticks) / (double)Stopwatch.Frequency;
                    if (sec > 0.05)
                    {
                        inSum += Math.Max(0, counters.Value.A - p.A) / sec;
                        outSum += Math.Max(0, counters.Value.B - p.B) / sec;
                        ready = true;
                    }
                }
                _prev[n.Id] = (counters.Value.A, counters.Value.B, now);
            }

            if (any)
                result[port.Device.Id] = new RateInfo(kind!, ready ? inSum : null, ready ? outSum : null, string.Join("; ", sources));
            else if (netOff)
                result[port.Device.Id] = new RateInfo("ağ", null, null, L.T("kapalı: ağ sürücüsüne sorgu gönderilmiyor", "off: no queries are sent to the network driver"), Off: true);
        }

        foreach (var k in _prev.Keys.Where(k => !seen.Contains(k)).ToList()) _prev.Remove(k);
        return result;
    }

    private (long, long)? ReadDisk(string diskId)
    {
        if (!_diskPath.TryGetValue(diskId, out var path))
        {
            path = UsbNative.GetInterfaces(UsbNative.GUID_DEVINTERFACE_DISK, diskId).FirstOrDefault();
            _diskPath[diskId] = path;
        }
        if (path is null) return null;
        using var h = UsbNative.OpenNoAccess(path);
        if (h is null) return null;
        var buf = UsbNative.Ioctl(h, UsbNative.IOCTL_DISK_PERFORMANCE, new byte[88], out int n);
        if (buf is null || n < 16) return null;
        return (BitConverter.ToInt64(buf, 0), BitConverter.ToInt64(buf, 8));
    }

    /// <summary>Bağdaştırıcı listesi 60 sn önbellekte tutulur (her saniye tüm bağdaştırıcılar sayılmaz).</summary>
    private Dictionary<string, NetworkInterface> Nics()
    {
        long now = Stopwatch.GetTimestamp();
        if (_nics == null || (now - _nicsTicks) / (double)Stopwatch.Frequency > 60)
        {
            _nics = SafeNics();
            _nicsTicks = now;
        }
        return _nics;
    }

    private static Dictionary<string, NetworkInterface> SafeNics()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, NetworkInterface>();
        }
    }

    private static (long, long)? ReadNet(string id, Dictionary<string, NetworkInterface> nics, out string? name)
    {
        name = null;
        if (Native.CM_Locate_DevNodeW(out uint inst, id, 0) != Native.CR_SUCCESS) return null;
        string? driver = Native.GetString(inst, UsbNative.Driver);
        if (driver is null) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driver}");
            if (key?.GetValue("NetCfgInstanceId") is not string guid) return null;
            if (!nics.TryGetValue(guid, out var nic)) return null;
            var s = nic.GetIPStatistics();
            name = nic.Name;
            return (s.BytesReceived, s.BytesSent);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Doğrulama: herhangi bir disk örnek yolu için birikimli sayaçları okur.</summary>
    public (long Read, long Written)? ProbeDisk(string diskId) => ReadDisk(diskId);
}
